using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.CoreWCF;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using Xunit;

namespace CoreXml.CoreWCF.Security.Tests;

[Collection(SequentialAllocationCollection.Name)]
public sealed class P29CoreWcfSecurityAllocationTests
{
    private const string Issuer = "https://sts.example.invalid/xua";
    private const string Audience = "https://gateway.example.invalid/xcpd";
    private const string EchoAction = "urn:example:echo";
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
        using X509Certificate2 ephemeral = req.CreateSelfSigned(FixedNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    private static byte[] CreateWsSecEnvelope(string messageId, string extraHeaderXml = "") =>
        Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{EchoAction}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{Audience}</a:To>" +
            $"<a:MessageID>{messageId}</a:MessageID>" +
            extraHeaderXml +
            "</s:Header>" +
            "<s:Body><Echo xmlns=\"urn:example:echo\">hello-p29</Echo></s:Body>" +
            "</s:Envelope>");

    [Fact]
    public async Task WsSecuritySoapProtector_SignedOnly_And_SignThenEncrypt_LowAllocationAndRoundTrip()
    {
        using X509Certificate2 clientCert = CreateCertificate("p29-wssec-client");
        using X509Certificate2 serviceCert = CreateCertificate("p29-wssec-service");
        var clock = new FixedTimeProvider(FixedNow);

        var signOpts = new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            TimeProvider = clock,
        };
        var signValOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
        };

        var encOpts = new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(serviceCert),
            TimeProvider = clock,
        };
        var encValOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(serviceCert),
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
        };

        // Warmup both modes so JIT / static caches are populated
        byte[] warmupEnv = CreateWsSecEnvelope("urn:uuid:warmup-1");
        byte[] warmSigned = await WsSecuritySoapProtector.ProtectAsync(warmupEnv, signOpts);
        using (ValidatedSoapEnvelope v = await WsSecuritySoapProtector.ValidateAsync(warmSigned, signValOpts))
        {
            Assert.Equal(EchoAction, v.Context.VerifiedAction);
            Assert.Equal(Audience, v.Context.VerifiedTo);
        }

        byte[] warmEncrypted = await WsSecuritySoapProtector.ProtectAsync(warmupEnv, encOpts);
        using (ValidatedSoapEnvelope v = await WsSecuritySoapProtector.ValidateAsync(warmEncrypted, encValOpts))
        {
            Assert.Equal(EchoAction, v.Context.VerifiedAction);
            Assert.Equal(Audience, v.Context.VerifiedTo);
        }

        // Measure single-iteration allocations for SignedOnly protect + validate
        byte[] env = CreateWsSecEnvelope("urn:uuid:p29-alloc-1");
        long p0 = GC.GetAllocatedBytesForCurrentThread();
        byte[] signed = await WsSecuritySoapProtector.ProtectAsync(env, signOpts);
        long pAlloc = GC.GetAllocatedBytesForCurrentThread() - p0;

        long v0 = GC.GetAllocatedBytesForCurrentThread();
        using (ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(signed, signValOpts))
        {
            long vAlloc = GC.GetAllocatedBytesForCurrentThread() - v0;
            Assert.Equal("urn:uuid:p29-alloc-1", validated.Context.VerifiedMessageId);
            Assert.Equal(EchoAction, validated.Context.VerifiedAction);
            Assert.InRange(pAlloc, 1, 160 * 1024);
            Assert.InRange(vAlloc, 1, 160 * 1024);
        }

        // Also verify pre-signed SAML assertion inside existing <wsse:Security> preserves offset shifting + XUA validation
        byte[] assertion = BuildSignedSamlAssertion("_p29_saml_1", clientCert, "urn:oasis:names:tc:SAML:2.0:cm:bearer");
        string assertionText = Encoding.UTF8.GetString(assertion);
        byte[] samlSoap = CreateWsSecEnvelope(
            "urn:uuid:p29-saml-1",
            $"<wsse:Security xmlns:wsse=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\" s:mustUnderstand=\"1\">{assertionText}</wsse:Security>");
        byte[] protectedSamlSoap = await WsSecuritySoapProtector.ProtectAsync(samlSoap, signOpts);
        var samlValOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
            XuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
                ValidIssuers = [Issuer],
                ValidAudiences = [Audience],
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = clock,
            }),
            RequireXuaAssertion = true,
        };
        using ValidatedSoapEnvelope validatedSaml = await WsSecuritySoapProtector.ValidateAsync(protectedSamlSoap, samlValOpts);
        Assert.Equal("urn:uuid:p29-saml-1", validatedSaml.Context.VerifiedMessageId);
        Assert.Equal("_p29_saml_1", validatedSaml.Context.XuaContext?.AssertionId);
    }

    [Fact]
    public async Task XuaSamlAssertionValidator_SingleAndDualVerify_And_HoK_MultiKeyInfo_ParityAndAlloc()
    {
        using X509Certificate2 idpCert = CreateCertificate("p29-xua-idp");
        using X509Certificate2 otherHolder = CreateCertificate("p29-xua-other-holder");
        using X509Certificate2 matchingHolder = CreateCertificate("p29-xua-matching-holder");
        var clock = new FixedTimeProvider(FixedNow);

        byte[] bearerAssertion = BuildSignedSamlAssertion("_p29_xua_bearer", idpCert, "urn:oasis:names:tc:SAML:2.0:cm:bearer");
        byte[] bearerSoap = WrapAssertionInSoap12(bearerAssertion);

        var singleValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
            VerificationMode = XuaVerificationMode.SingleVerify,
        });

        var dualValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
            VerificationMode = XuaVerificationMode.DualVerify,
        });

        // Warmup with extra xmlns declarations hoisted from Envelope/Header (tests DualVerify MoveToDirectSamlAssertionElement + IdentityModel C14N)
        byte[] warmupSoap = WrapAssertionInSoap12(
            BuildSignedSamlAssertion("_p29_warm_1", idpCert, "urn:oasis:names:tc:SAML:2.0:cm:bearer"),
            extraEnvelopeNs: " xmlns:ext=\"urn:example:ext\"");
        _ = singleValidator.Validate(warmupSoap);
        _ = dualValidator.Validate(warmupSoap);

        long s0 = GC.GetAllocatedBytesForCurrentThread();
        AuthenticatedXuaContext singleRes = singleValidator.Validate(bearerSoap);
        long sAlloc = GC.GetAllocatedBytesForCurrentThread() - s0;
        Assert.Equal("_p29_xua_bearer", singleRes.AssertionId);
        Assert.InRange(sAlloc, 1, 192 * 1024);

        byte[] bearerSoap2 = WrapAssertionInSoap12(
            BuildSignedSamlAssertion("_p29_xua_bearer_2", idpCert, "urn:oasis:names:tc:SAML:2.0:cm:bearer"),
            extraEnvelopeNs: " xmlns:ext=\"urn:example:ext\"");
        long d0 = GC.GetAllocatedBytesForCurrentThread();
        AuthenticatedXuaContext dualRes = dualValidator.Validate(bearerSoap2);
        long dAlloc = GC.GetAllocatedBytesForCurrentThread() - d0;
        Assert.Equal("_p29_xua_bearer_2", dualRes.AssertionId);
        Assert.InRange(dAlloc, 1, 256 * 1024);

        // Multi-KeyInfo Holder-of-Key validation (exercises streaming Utf8XmlReader + BuildKeyInfoWithInheritedNamespaces on 2nd KeyInfo)
        byte[] multiKeyInfoHok = BuildMultiKeyInfoHokAssertion("_p29_hok_multi", idpCert, otherHolder, matchingHolder);
        byte[] hokSoap = WrapAssertionInSoap12(multiKeyInfoHok);
        var hokValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = new BoundedMemoryReplayCache(16),
            TimeProvider = clock,
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.HolderOfKey,
        });
        AuthenticatedXuaContext hokCtx = hokValidator.Validate(hokSoap, new XuaProofOfPossession
        {
            TlsClientCertificate = matchingHolder,
        });
        Assert.Equal("_p29_hok_multi", hokCtx.AssertionId);
        Assert.True(hokCtx.Principal.Identity?.IsAuthenticated);

        await Task.CompletedTask;
    }

    [Fact]
    public void WsTrustSerializer_RstRstrRstrc_RoundTrip_And_LowAllocation()
    {
        using X509Certificate2 stsCert = CreateCertificate("p29-sts");
        using X509Certificate2 holderCert = CreateCertificate("p29-holder");

        var simpleRst = new WsTrustRequestSecurityToken
        {
            Version = WsTrustVersion.WsTrust14,
            Context = "ctx-fast-01",
            RequestType = WsTrustConstants.IssueRequestType,
            TokenType = WsTrustConstants.Saml2TokenType,
            AppliesTo = new WsAddressingEndpointReference(Audience),
            KeyType = WsTrustConstants.PublicKeyKeyType,
            KeySize = 2048,
            Lifetime = new WsTrustLifetime(FixedNow, FixedNow.AddHours(1)),
            UseKeyCertificateDer = holderCert.RawData,
            ActAsRawXmlUtf8 = "<saml:NameID xmlns:saml=\"urn:oasis:names:tc:SAML:2.0:assertion\">dr.jane</saml:NameID>"u8.ToArray(),
            ClaimsDialect = WsTrustConstants.IdentityClaimsDialect,
        };
        simpleRst.Claims.Add(new WsTrustClaimType("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse"));

        // Warmup simple RST serialize + deserialize
        byte[] warmRst = WsTrustSerializer.SerializeRst(simpleRst);
        _ = WsTrustSerializer.DeserializeRst(warmRst);

        long s0 = GC.GetAllocatedBytesForCurrentThread();
        byte[] rstBytes = WsTrustSerializer.SerializeRst(simpleRst);
        long sAlloc = GC.GetAllocatedBytesForCurrentThread() - s0;

        long d0 = GC.GetAllocatedBytesForCurrentThread();
        WsTrustRequestSecurityToken parsedSimple = WsTrustSerializer.DeserializeRst(rstBytes);
        long dAlloc = GC.GetAllocatedBytesForCurrentThread() - d0;

        Assert.Equal(Audience, parsedSimple.AppliesTo?.Address);
        Assert.Empty(parsedSimple.AppliesTo!.ReferenceParameters);
        Assert.Equal(2048, parsedSimple.KeySize);
        Assert.True(CryptographicOperations.FixedTimeEquals(parsedSimple.UseKeyCertificateDer.Span, holderCert.RawData));
        Assert.InRange(sAlloc, 1, 24 * 1024);
        Assert.InRange(dAlloc, 1, 24 * 1024);

        // RSTR / RSTRC single-pass extract + low alloc
        byte[] assertion = BuildSignedSamlAssertion("_p29_sts_1", stsCert, "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key");
        var rstrc = new WsTrustRequestSecurityTokenResponseCollection();
        rstrc.Responses.Add(new WsTrustRequestSecurityTokenResponse
        {
            Context = "ctx-fast-01",
            TokenType = WsTrustConstants.Saml2TokenType,
            AppliesTo = new WsAddressingEndpointReference(Audience),
            Lifetime = new WsTrustLifetime(FixedNow, FixedNow.AddMinutes(30)),
            RequestedSecurityTokenUtf8 = assertion,
            RequestedAttachedReferenceId = "_p29_sts_1",
            RequestedUnattachedReferenceId = "_p29_sts_1",
        });

        byte[] rstrcBytes = WsTrustSerializer.SerializeRstrCollection(rstrc);
        _ = WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8(rstrcBytes);

        long e0 = GC.GetAllocatedBytesForCurrentThread();
        byte[] extracted = WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8(rstrcBytes);
        long eAlloc = GC.GetAllocatedBytesForCurrentThread() - e0;

        Assert.Equal(assertion, extracted);
        Assert.InRange(eAlloc, 1, 16 * 1024);
    }

    [Fact]
    public async Task SoapAttachmentProcessor_DiskSpill_And_SwaEncrypted_ParityAndCleanup()
    {
        using X509Certificate2 senderCert = CreateCertificate("p29-att-sender");
        using X509Certificate2 recipientCert = CreateCertificate("p29-att-recipient");
        var clock = new FixedTimeProvider(FixedNow);
        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-p29-att-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);

        try
        {
            byte[] docPayload = new byte[4096];
            RandomNumberGenerator.Fill(docPayload);

            byte[] mtomSoap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{EchoAction}</a:Action><a:To s:mustUnderstand=\"1\">{Audience}</a:To><a:MessageID>urn:uuid:p29-att-mtom</a:MessageID></s:Header>" +
                "<s:Body><xdsb:Req xmlns:xdsb=\"urn:ihe:iti:xds-b:2007\" xmlns:xop=\"http://www.w3.org/2004/08/xop/include\">" +
                "<xdsb:Document id=\"urn:uuid:doc-spill\"><xop:Include href=\"cid:doc-spill@example.invalid\"/></xdsb:Document>" +
                "</xdsb:Req></s:Body></s:Envelope>");

            using var mtomStream = new MemoryStream();
            string mtomCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                mtomSoap,
                [new SoapAttachmentInput { ContentId = "doc-spill@example.invalid", PayloadBytes = docPayload }],
                mtomStream,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    TimeProvider = clock,
                });

            mtomStream.Position = 0;
            using (ValidatedSoapAttachmentPackage spillPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                mtomStream,
                mtomCt,
                new SoapAttachmentValidationOptions
                {
                    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedV1,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
                    ReplayCache = new BoundedMemoryReplayCache(32),
                    TimeProvider = clock,
                    Limits = new SoapAttachmentLimits
                    {
                        StagingDirectory = stagingDir,
                        MaxInMemoryPartBytes = 128, // force disk-backed spill + XmlPrefixedReadStream path
                    },
                }))
            {
                Assert.Single(spillPkg.Attachments);
                Assert.True(spillPkg.Attachments[0].WasSpilledToDisk);
                Assert.Equal(docPayload, spillPkg.Attachments[0].ToArray());
            }
            Assert.Empty(Directory.GetFiles(stagingDir));

            // SwA Encrypted multipart exercises SoapAttachmentProcessor.Encryption zero-copy / pooled paths
            byte[] swaSoap = Encoding.UTF8.GetBytes(
                "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
                $"<s:Header><a:Action s:mustUnderstand=\"1\">{EchoAction}</a:Action><a:To s:mustUnderstand=\"1\">{Audience}</a:To><a:MessageID>urn:uuid:p29-att-swa</a:MessageID></s:Header>" +
                "<s:Body><Provide xmlns=\"urn:ihe:iti:xds-b:2007\">ok</Provide></s:Body></s:Envelope>");

            using var swaStream = new MemoryStream();
            string swaCt = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                swaSoap,
                [new SoapAttachmentInput { ContentId = "att-swa@example.invalid", PayloadBytes = docPayload, ContentType = "application/pdf" }],
                swaStream,
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.SwaCompleteSignThenEncryptV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(recipientCert),
                    TimeProvider = clock,
                });

            swaStream.Position = 0;
            using (ValidatedSoapAttachmentPackage swaPkg = await SoapAttachmentProcessor.ValidateMultipartAsync(
                swaStream,
                swaCt,
                new SoapAttachmentValidationOptions
                {
                    Profile = SoapAttachmentSecurityProfile.SwaCompleteSignThenEncryptV1,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], enforceValidityWindow: true, timeProvider: clock),
                    DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(recipientCert),
                    ReplayCache = new BoundedMemoryReplayCache(32),
                    TimeProvider = clock,
                    Limits = new SoapAttachmentLimits { StagingDirectory = stagingDir },
                }))
            {
                Assert.Single(swaPkg.Attachments);
                Assert.Equal(docPayload, swaPkg.Attachments[0].ToArray());
            }
            Assert.Empty(Directory.GetFiles(stagingDir));
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    private static byte[] BuildSignedSamlAssertion(string assertionId, X509Certificate2 idpCert, string confirmationMethodUri)
    {
        string notBefore = FixedNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string notOnOrAfter = FixedNow.AddMinutes(30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string issueInstant = FixedNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        string xml = $"""
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="{assertionId}" Version="2.0" IssueInstant="{issueInstant}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject>
                <saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified">dr.p29@hospital.example</saml:NameID>
                <saml:SubjectConfirmation Method="{confirmationMethodUri}">
                  <saml:SubjectConfirmationData NotOnOrAfter="{notOnOrAfter}"/>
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

        return XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            selector,
            XmlSigningCredentials.FromCertificate(idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
    }

    private static byte[] BuildMultiKeyInfoHokAssertion(
        string assertionId,
        X509Certificate2 idpCert,
        X509Certificate2 otherHolder,
        X509Certificate2 matchingHolder)
    {
        string notBefore = FixedNow.AddMinutes(-5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string notOnOrAfter = FixedNow.AddMinutes(30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string issueInstant = FixedNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        string xml = $"""
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" xmlns:ds="http://www.w3.org/2000/09/xmldsig#" ID="{assertionId}" Version="2.0" IssueInstant="{issueInstant}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject>
                <saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified">dr.hok@hospital.example</saml:NameID>
                <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:holder-of-key">
                  <saml:SubjectConfirmationData NotOnOrAfter="{notOnOrAfter}">
                    <ds:KeyInfo>
                      <ds:X509Data>
                        <ds:X509Certificate>{Convert.ToBase64String(otherHolder.RawData)}</ds:X509Certificate>
                      </ds:X509Data>
                    </ds:KeyInfo>
                    <ds:KeyInfo>
                      <ds:X509Data>
                        <ds:X509Certificate>{Convert.ToBase64String(matchingHolder.RawData)}</ds:X509Certificate>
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

        return XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            selector,
            XmlSigningCredentials.FromCertificate(idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
    }

    private static byte[] WrapAssertionInSoap12(byte[] assertionUtf8, string extraEnvelopeNs = "")
    {
        string assertionXml = Encoding.UTF8.GetString(assertionUtf8);
        string soap = $"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd"{extraEnvelopeNs}>
              <s:Header>
                <a:Action s:mustUnderstand="1">urn:ihe:iti:2007:CrossGatewayQuery</a:Action>
                <a:MessageID>urn:uuid:{Guid.NewGuid():D}</a:MessageID>
                <a:To s:mustUnderstand="1">{Audience}</a:To>
                <wsse:Security s:mustUnderstand="1">{assertionXml}</wsse:Security>
              </s:Header>
              <s:Body>
                <Ping xmlns="urn:example:ping">ok</Ping>
              </s:Body>
            </s:Envelope>
            """;
        return Encoding.UTF8.GetBytes(soap);
    }
}
