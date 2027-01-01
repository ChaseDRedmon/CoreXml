using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml.Cryptography;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class CoreWcfSecurityFailurePathTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);
    private const string Issuer = "https://idp.hospital.example";
    private const string Audience = "https://gateway.hospital.example/soap";
    private const string Action = "urn:example:action";

    [Test]
    public async Task UnsignedSamlAssertionTampering_DoesNotBurnSoapReplayKey()
    {
        using X509Certificate2 idpCert = CreateSelfSigned("CN=idp-replay-test.invalid");
        using X509Certificate2 soapCert = CreateSelfSigned("CN=soap-replay-test.invalid");
        var clock = new FixedTimeProvider(FixedNow);
        var soapReplay = new BoundedMemoryReplayCache(32);
        var xuaReplay = new BoundedMemoryReplayCache(32);

        byte[] assertion = BuildSignedSamlAssertion("_xua_unsigned_1", idpCert);
        byte[] soapWithXua = WrapAssertionInSoap12(assertion, "urn:uuid:soap-replay-1");
        WsSecuritySoapProfile profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signSamlAssertionWhenPresent: false);

        byte[] protectedSoap = await WsSecuritySoapProtector.ProtectAsync(
            soapWithXua,
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(soapCert),
                TimeProvider = clock,
            });

        byte[] tampered = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(protectedSoap).Replace("dr.alice@hospital.example", "dr.tampered@hospital.example", StringComparison.Ordinal));

        var validationOpts = new WsSecuritySoapValidationOptions
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([soapCert], clock),
            TimeProvider = clock,
            ReplayCache = soapReplay,
            XuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], clock),
                ValidIssuers = [Issuer],
                ValidAudiences = [Audience],
                TimeProvider = clock,
                ReplayCache = xuaReplay,
                AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.Bearer,
            }),
            RequireXuaAssertion = true,
        };

        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(tampered, validationOpts));

        soapReplay.Count.ShouldBe(0);
        xuaReplay.Count.ShouldBe(0);

        // Original legitimate envelope MUST still succeed immediately afterward.
        using ValidatedSoapEnvelope ok = await WsSecuritySoapProtector.ValidateAsync(protectedSoap, validationOpts);
        ok.Context.XuaContext.ShouldNotBeNull();
        ok.Context.XuaContext!.AssertionId.ShouldBe("_xua_unsigned_1");
        soapReplay.Count.ShouldBe(1);
        xuaReplay.Count.ShouldBe(1);
    }

    [Test]
    public async Task ReplayedSoapEnvelope_WithFreshAssertion_DoesNotBurnAssertionReplayKey()
    {
        using X509Certificate2 idpCert = CreateSelfSigned("CN=idp-replay2.invalid");
        using X509Certificate2 soapCert = CreateSelfSigned("CN=soap-replay2.invalid");
        var clock = new FixedTimeProvider(FixedNow);
        var soapReplay = new BoundedMemoryReplayCache(32);
        var xuaReplay = new BoundedMemoryReplayCache(32);

        WsSecuritySoapProfile profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signSamlAssertionWhenPresent: false);

        byte[] assertion1 = BuildSignedSamlAssertion("_xua_fresh_1", idpCert);
        byte[] assertion2 = BuildSignedSamlAssertion("_xua_fresh_2", idpCert);
        byte[] protectedSoap1 = await WsSecuritySoapProtector.ProtectAsync(
            WrapAssertionInSoap12(assertion1, "urn:uuid:msg-same"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(soapCert),
                TimeProvider = clock,
            });

        var validationOpts = new WsSecuritySoapValidationOptions
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([soapCert], clock),
            TimeProvider = clock,
            ReplayCache = soapReplay,
            XuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
            {
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], clock),
                ValidIssuers = [Issuer],
                ValidAudiences = [Audience],
                TimeProvider = clock,
                ReplayCache = xuaReplay,
                AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.Bearer,
            }),
            RequireXuaAssertion = true,
        };

        using (ValidatedSoapEnvelope first = await WsSecuritySoapProtector.ValidateAsync(protectedSoap1, validationOpts))
        {
            first.Context.XuaContext!.AssertionId.ShouldBe("_xua_fresh_1");
        }

        // Swap the unsigned assertion on the already-seen SOAP envelope to a fresh valid assertion2.
        string xml1 = Encoding.UTF8.GetString(protectedSoap1);
        int start = xml1.IndexOf("<saml:Assertion", StringComparison.Ordinal);
        int end = xml1.IndexOf("</saml:Assertion>", StringComparison.Ordinal) + "</saml:Assertion>".Length;
        byte[] replayedWithFreshAssertion = Encoding.UTF8.GetBytes(
            string.Concat(xml1.AsSpan(0, start), Encoding.UTF8.GetString(assertion2), xml1.AsSpan(end)));

        XmlSecurityException replayEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(replayedWithFreshAssertion, validationOpts));
        replayEx.FailureCode.ShouldBe("CXML_WSSEC_REPLAY_DETECTED");

        // assertion2 MUST NOT have been burned in xuaReplay!
        byte[] protectedSoap2 = await WsSecuritySoapProtector.ProtectAsync(
            WrapAssertionInSoap12(assertion2, "urn:uuid:msg-new"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(soapCert),
                TimeProvider = clock,
            });
        using ValidatedSoapEnvelope second = await WsSecuritySoapProtector.ValidateAsync(protectedSoap2, validationOpts);
        second.Context.XuaContext!.AssertionId.ShouldBe("_xua_fresh_2");
        soapReplay.Count.ShouldBe(2);
        xuaReplay.Count.ShouldBe(2);
    }

    [Test]
    public async Task XuaPrepareCancellation_DoesNotBurnSoapReplayKey()
    {
        using X509Certificate2 idpCert = CreateSelfSigned("CN=idp-cancel.invalid");
        using X509Certificate2 soapCert = CreateSelfSigned("CN=soap-cancel.invalid");
        var clock = new FixedTimeProvider(FixedNow);
        var soapReplay = new BoundedMemoryReplayCache(32);

        byte[] assertion = BuildSignedSamlAssertion("_xua_cancel_1", idpCert);
        byte[] protectedSoap = await WsSecuritySoapProtector.ProtectAsync(
            WrapAssertionInSoap12(assertion, "urn:uuid:msg-cancel-1"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(soapCert),
                TimeProvider = clock,
            });

        var throwingPolicy = new ThrowingTrustPolicy();
        var opts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([soapCert], clock),
            TimeProvider = clock,
            ReplayCache = soapReplay,
            XuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
            {
                SignerTrustPolicy = throwingPolicy,
                ValidIssuers = [Issuer],
                ValidAudiences = [Audience],
                TimeProvider = clock,
                AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.Bearer,
            }),
            RequireXuaAssertion = true,
        };

        await ShouldlyTestExtensions.ShouldThrowExactAsync<OperationCanceledException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(protectedSoap, opts));
        soapReplay.Count.ShouldBe(0);
    }

    [Test]
    public async Task EncryptedAttachmentTamper_AndReplayAndTruncation_StripInnerExceptionsAndLeakZeroSpillFiles()
    {
        string stagingDir = Path.Combine(Path.GetTempPath(), "stx-1523-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingDir);
        try
        {
            var clock = new FixedTimeProvider(FixedNow);
            using X509Certificate2 senderCert = CreateSelfSigned("CN=att-1523-sender.invalid");
            using X509Certificate2 recvCert = CreateSelfSigned("CN=att-1523-recv.invalid");
            byte[] payload = new byte[4096];
            RandomNumberGenerator.Fill(payload);

            byte[] soap = Encoding.UTF8.GetBytes($"""
                <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing">
                  <s:Header>
                    <a:Action>{Action}</a:Action>
                    <a:To>{Audience}</a:To>
                    <a:MessageID>urn:uuid:att-1523</a:MessageID>
                  </s:Header>
                  <s:Body><Doc xmlns="urn:example:doc">payload</Doc></s:Body>
                </s:Envelope>
                """);

            SoapAttachmentSecurityProfile profile = SoapAttachmentSecurityProfile.SwaCompleteSignThenEncryptV1;
            var limits = new SoapAttachmentLimits
            {
                MaxInMemoryPartBytes = 256,
                StagingDirectory = stagingDir,
            };

            using var wireStream = new MemoryStream();
            string contentType = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                soap,
                [
                    new SoapAttachmentInput
                    {
                        ContentId = "att-1@example.invalid",
                        ContentType = "application/octet-stream",
                        TransferEncoding = SoapAttachmentTransferEncoding.Binary,
                        PayloadBytes = payload,
                    },
                ],
                wireStream,
                new SoapAttachmentProtectionOptions
                {
                    Profile = profile,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(senderCert),
                    EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(recvCert, "recv-1523"),
                    TimeProvider = clock,
                    Limits = limits,
                });

            byte[] validWire = wireStream.ToArray();
            var replayCache = new BoundedMemoryReplayCache(32);
            var valOpts = new SoapAttachmentValidationOptions
            {
                Profile = profile,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([senderCert], clock),
                DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(recvCert, "recv-1523"),
                ReplayCache = replayCache,
                TimeProvider = clock,
                Limits = limits,
                AllowedActions = [Action],
            };

            // 1. Tamper encrypted attachment payload byte -> CXML_SEC_DECRYPTION_FAILED with InnerException == null and zero leaked temp files.
            byte[] tamperedWire = validWire.ToArray();
            int marker = tamperedWire.AsSpan().IndexOf("application/octet-stream"u8);
            marker.ShouldBeGreaterThan(0);
            int tamperIdx = Math.Min(tamperedWire.Length - 20, marker + 200);
            tamperedWire[tamperIdx] ^= 0xFF;

            XmlSecurityException decEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(tamperedWire), contentType, valOpts));
            decEx.FailureCode.ShouldBe("CXML_SEC_DECRYPTION_FAILED");
            decEx.InnerException.ShouldBeNull();
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 2. Valid round-trip followed by replay rejection -> zero leaked temp files.
            using (ValidatedSoapAttachmentPackage pkg = await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(validWire), contentType, valOpts))
            {
                pkg.Attachments.ShouldHaveSingleItem().ToArray().ShouldBe(payload);
            }
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            XmlSecurityException replayEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(validWire), contentType, valOpts));
            replayEx.FailureCode.ShouldBe("CXML_WSSEC_REPLAY_DETECTED");
            Directory.GetFiles(stagingDir).ShouldBeEmpty();

            // 3. Truncated multipart stream -> fails cleanly with zero leaked temp files.
            byte[] truncated = validWire[..(validWire.Length / 2)];
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(new MemoryStream(truncated), contentType, valOpts));
            Directory.GetFiles(stagingDir).ShouldBeEmpty();
        }
        finally
        {
            if (Directory.Exists(stagingDir))
                Directory.Delete(stagingDir, recursive: true);
        }
    }

    private static X509Certificate2 CreateSelfSigned(string subject)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(FixedNow.AddDays(-1), FixedNow.AddDays(30));
    }

    private static byte[] WrapAssertionInSoap12(byte[] assertionUtf8, string messageId) =>
        Encoding.UTF8.GetBytes($"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:a="http://www.w3.org/2005/08/addressing"
                        xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
              <s:Header>
                <a:Action>{Action}</a:Action>
                <a:To>{Audience}</a:To>
                <a:MessageID>{messageId}</a:MessageID>
                <wsse:Security s:mustUnderstand="true">{Encoding.UTF8.GetString(assertionUtf8)}</wsse:Security>
              </s:Header>
              <s:Body><Query xmlns="urn:example:doc"/></s:Body>
            </s:Envelope>
            """);

    private static byte[] BuildSignedSamlAssertion(string id, X509Certificate2 idpCert)
    {
        string notBefore = FixedNow.AddMinutes(-5).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        string notAfter = FixedNow.AddMinutes(10).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        string raw = $"""
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="{id}" IssueInstant="{notBefore}" Version="2.0">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject>
                <saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified">dr.alice@hospital.example</saml:NameID>
                <saml:SubjectConfirmation Method="urn:oasis:names:tc:SAML:2.0:cm:bearer">
                  <saml:SubjectConfirmationData NotOnOrAfter="{notAfter}" Recipient="{Audience}"/>
                </saml:SubjectConfirmation>
              </saml:Subject>
              <saml:Conditions NotBefore="{notBefore}" NotOnOrAfter="{notAfter}">
                <saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>
              </saml:Conditions>
              <saml:AuthnStatement AuthnInstant="{notBefore}">
                <saml:AuthnContext>
                  <saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport</saml:AuthnContextClassRef>
                </saml:AuthnContext>
              </saml:AuthnStatement>
            </saml:Assertion>
            """;

        return XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(raw),
            XmlTargetSelector.ForIdentifiedElement(
                new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
                XmlIdAttributeRule.SamlId),
            XmlSigningCredentials.FromCertificate(idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
    }

    private sealed class ThrowingTrustPolicy : IXmlSignerTrustPolicy
    {
        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint hint)
            => throw new OperationCanceledException("Simulated cancellation during XUA stage 5.");

        public XmlTrustDecision EvaluateSigner(XmlSignerEvaluationContext context)
            => throw new OperationCanceledException("Simulated cancellation during XUA stage 5.");

        public XmlTrustDecision EvaluateSigner(X509Certificate2 verifiedCertificate, XmlSignatureAlgorithm algorithm, int minimumRsaKeySizeBits)
            => throw new OperationCanceledException("Simulated cancellation during XUA stage 5.");
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
