using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.CoreWCF.Security;
using System.Text.Xml.Cryptography;

namespace System.Text.Xml.Fuzzing.Targets;

internal static class SoapFuzzTarget
{
    private const string Issuer = "https://idp.fuzz.invalid/xua";
    private const string Audience = "https://gateway.fuzz.invalid/xua";
    private const string ActionUri = "urn:fuzz:soap:Action";
    private const string ToUri = "https://gateway.fuzz.invalid/service";
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static readonly XmlSecurityLimits BoundedLimits = new()
    {
        MaxInputBytes = 65_536,
        MaxDecodedCharacters = 65_536,
        MaxDepth = 32,
        MaxAttributesPerElement = 32,
        MaxNamespaceBindings = 32,
        MaxIdsInDocument = 64,
        MaxReferences = 8,
        MaxDecodedBase64Bytes = 32_768,
        MaxExpandedCanonicalBytes = 131_072,
        MaxAggregateWorkUnits = 250_000,
    };

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class SoapBaseline
    {
        public required X509Certificate2 Cert { get; init; }
        public required PinnedCertificateTrustPolicy TrustPolicy { get; init; }
        public required FixedClock Clock { get; init; }
        public required string ValidXuaSoapXml { get; init; }
        public required string ValidSignedAssertionXml { get; init; }
        public required string ValidWsSecSoapXml { get; init; }
        public required byte[] ExpiredXuaSoapUtf8 { get; init; }
        public required byte[] FutureXuaSoapUtf8 { get; init; }
        public required byte[] WrongAudienceXuaSoapUtf8 { get; init; }
        public required byte[] WrongSubjectConfXuaSoapUtf8 { get; init; }
    }

    private static readonly Lazy<SoapBaseline> Baseline = new(CreateBaseline);

    private static SoapBaseline CreateBaseline()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=fuzz-soap.stx.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        using X509Certificate2 ephemeral = req.CreateSelfSigned(FixedNow.AddDays(-1), FixedNow.AddDays(30));
        X509Certificate2 cert = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);

        var clock = new FixedClock(FixedNow);
        var trust = new PinnedCertificateTrustPolicy([cert], enforceValidityWindow: true, timeProvider: clock, requireDigitalSignatureKeyUsage: true);

        byte[] validAssertion = BuildSignedAssertion(cert, "_fuzz_assert_1", FixedNow.AddMinutes(-5), FixedNow.AddMinutes(30), Audience, "urn:oasis:names:tc:SAML:2.0:cm:bearer");
        string validAssertionStr = Encoding.UTF8.GetString(validAssertion);
        string validXuaSoap = WrapInSoap12(validAssertionStr);

        // Freshly-signed assertions with invalid semantic policies (proves policy checks reject even valid signatures!)
        byte[] expiredSoap = Encoding.UTF8.GetBytes(WrapInSoap12(Encoding.UTF8.GetString(
            BuildSignedAssertion(cert, "_fuzz_assert_exp", FixedNow.AddMinutes(-30), FixedNow.AddMinutes(-1), Audience, "urn:oasis:names:tc:SAML:2.0:cm:bearer"))));
        byte[] futureSoap = Encoding.UTF8.GetBytes(WrapInSoap12(Encoding.UTF8.GetString(
            BuildSignedAssertion(cert, "_fuzz_assert_fut", FixedNow.AddMinutes(5), FixedNow.AddMinutes(30), Audience, "urn:oasis:names:tc:SAML:2.0:cm:bearer"))));
        byte[] wrongAudSoap = Encoding.UTF8.GetBytes(WrapInSoap12(Encoding.UTF8.GetString(
            BuildSignedAssertion(cert, "_fuzz_assert_aud", FixedNow.AddMinutes(-5), FixedNow.AddMinutes(30), "https://wrong.fuzz.invalid/aud", "urn:oasis:names:tc:SAML:2.0:cm:bearer"))));
        byte[] wrongCmSoap = Encoding.UTF8.GetBytes(WrapInSoap12(Encoding.UTF8.GetString(
            BuildSignedAssertion(cert, "_fuzz_assert_cm", FixedNow.AddMinutes(-5), FixedNow.AddMinutes(30), Audience, "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key"))));

        // Valid WS-Security 1.1.1 signed SOAP 1.2 envelope
        string unsignedWsSec = $"""
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing">
              <s:Header>
                <a:Action s:mustUnderstand="1">{ActionUri}</a:Action>
                <a:MessageID>urn:uuid:11111111-2222-3333-4444-555555555555</a:MessageID>
                <a:To s:mustUnderstand="1">{ToUri}</a:To>
              </s:Header>
              <s:Body>
                <Ping xmlns="urn:fuzz:soap"><Value>LEGIT</Value></Ping>
              </s:Body>
            </s:Envelope>
            """;

        byte[] signedWsSec = WsSecuritySoapProtector.ProtectAsync(
            Encoding.UTF8.GetBytes(unsignedWsSec),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(cert),
                Limits = BoundedLimits,
                TimeProvider = clock,
                TimestampLifetime = TimeSpan.FromMinutes(5),
            }).AsTask().GetAwaiter().GetResult();

        return new SoapBaseline
        {
            Cert = cert,
            TrustPolicy = trust,
            Clock = clock,
            ValidXuaSoapXml = validXuaSoap,
            ValidSignedAssertionXml = validAssertionStr,
            ValidWsSecSoapXml = Encoding.UTF8.GetString(signedWsSec),
            ExpiredXuaSoapUtf8 = expiredSoap,
            FutureXuaSoapUtf8 = futureSoap,
            WrongAudienceXuaSoapUtf8 = wrongAudSoap,
            WrongSubjectConfXuaSoapUtf8 = wrongCmSoap,
        };
    }

    private static byte[] BuildSignedAssertion(
        X509Certificate2 cert,
        string assertionId,
        DateTimeOffset notBefore,
        DateTimeOffset notOnOrAfter,
        string audience,
        string confirmationMethod)
    {
        string nb = notBefore.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string noa = notOnOrAfter.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        string issue = FixedNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        string xml = $"""
            <saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="{assertionId}" Version="2.0" IssueInstant="{issue}">
              <saml:Issuer>{Issuer}</saml:Issuer>
              <saml:Subject>
                <saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:unspecified">fuzz-user</saml:NameID>
                <saml:SubjectConfirmation Method="{confirmationMethod}">
                  <saml:SubjectConfirmationData NotOnOrAfter="{noa}"/>
                </saml:SubjectConfirmation>
              </saml:Subject>
              <saml:Conditions NotBefore="{nb}" NotOnOrAfter="{noa}">
                <saml:AudienceRestriction>
                  <saml:Audience>{audience}</saml:Audience>
                </saml:AudienceRestriction>
              </saml:Conditions>
              <saml:AuthnStatement AuthnInstant="{issue}">
                <saml:AuthnContext>
                  <saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:X509</saml:AuthnContextClassRef>
                </saml:AuthnContext>
              </saml:AuthnStatement>
              <saml:AttributeStatement>
                <saml:Attribute Name="urn:oasis:names:tc:xspa:1.0:subject:subject-id"><saml:AttributeValue>Fuzz Doctor</saml:AttributeValue></saml:Attribute>
                <saml:Attribute Name="urn:ihe:iti:xca:2010:homeCommunityId"><saml:AttributeValue>urn:oid:2.16.840.1.113883.3.99999</saml:AttributeValue></saml:Attribute>
              </saml:AttributeStatement>
            </saml:Assertion>
            """;

        XmlTargetSelector selector = XmlTargetSelector.ForIdentifiedElement(
            new XmlExpandedName("Assertion", "urn:oasis:names:tc:SAML:2.0:assertion"),
            XmlIdAttributeRule.SamlId);

        return XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(xml),
            selector,
            XmlSigningCredentials.FromCertificate(cert),
            new XmlSigningOptions
            {
                Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1,
                Limits = BoundedLimits,
            });
    }

    private static string WrapInSoap12(string assertionXml) =>
        $"""
        <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">
          <s:Header>
            <a:Action s:mustUnderstand="1">{ActionUri}</a:Action>
            <a:MessageID>urn:uuid:aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</a:MessageID>
            <a:To s:mustUnderstand="1">{ToUri}</a:To>
            <wsse:Security s:mustUnderstand="1">
              {assertionXml}
            </wsse:Security>
          </s:Header>
          <s:Body>
            <Ping xmlns="urn:fuzz:soap"><Value>LEGIT</Value></Ping>
          </s:Body>
        </s:Envelope>
        """;

    public static void Run(FuzzInput input)
    {
        SoapBaseline b = Baseline.Value;

        var xuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = b.TrustPolicy,
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = new BoundedMemoryReplayCache(maxEntries: 64),
            Limits = BoundedLimits,
            TimeProvider = b.Clock,
            RequireMustUnderstand = true,
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.Bearer,
        });

        var wsSecOptions = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = b.TrustPolicy,
            ReplayCache = new BoundedMemoryReplayCache(maxEntries: 64),
            Limits = BoundedLimits,
            TimeProvider = b.Clock,
            AllowedActions = [ActionUri],
            AllowedRecipients = [ToUri],
        };

        int mode = input.MutationSelector % 12;
        switch (mode)
        {
            case 0:
                AssertXuaRejects(xuaValidator, b.ExpiredXuaSoapUtf8, "Expired SAML Conditions");
                break;

            case 1:
                AssertXuaRejects(xuaValidator, b.FutureXuaSoapUtf8, "Future SAML Conditions");
                break;

            case 2:
                AssertXuaRejects(xuaValidator, b.WrongAudienceXuaSoapUtf8, "Wrong SAML Audience");
                break;

            case 3:
                AssertXuaRejects(xuaValidator, b.WrongSubjectConfXuaSoapUtf8, "Disallowed SubjectConfirmation Method");
                break;

            case 4:
                // Duplicate Assertion / XSW wrap inside wsse:Security
                byte[] dupAssertion = Encoding.UTF8.GetBytes(
                    b.ValidXuaSoapXml.Replace("</wsse:Security>", b.ValidSignedAssertionXml + "</wsse:Security>", StringComparison.Ordinal));
                AssertXuaRejects(xuaValidator, dupAssertion, "Duplicate SAML Assertion / XSW");
                break;

            case 5:
                // SOAP 1.1 namespace mismatch
                byte[] soap11Xua = Encoding.UTF8.GetBytes(
                    b.ValidXuaSoapXml.Replace("http://www.w3.org/2003/05/soap-envelope", "http://schemas.xmlsoap.org/soap/envelope/", StringComparison.Ordinal));
                AssertXuaRejects(xuaValidator, soap11Xua, "SOAP 1.1 namespace sent to SOAP 1.2 XUA validator");

                byte[] soap11WsSec = Encoding.UTF8.GetBytes(
                    b.ValidWsSecSoapXml.Replace("http://www.w3.org/2003/05/soap-envelope", "http://schemas.xmlsoap.org/soap/envelope/", StringComparison.Ordinal));
                AssertWsSecRejects(soap11WsSec, wsSecOptions, "SOAP 1.1 namespace sent to SOAP 1.2 WS-Security validator");
                break;

            case 6:
                // DOCTYPE injection inside SOAP envelope
                byte[] dtdXua = Encoding.UTF8.GetBytes("<!DOCTYPE s:Envelope [<!ENTITY x \"y\">]>" + b.ValidXuaSoapXml);
                AssertXuaRejects(xuaValidator, dtdXua, "DOCTYPE in XUA SOAP envelope");

                byte[] dtdWsSec = Encoding.UTF8.GetBytes("<!DOCTYPE s:Envelope [<!ENTITY x \"y\">]>" + b.ValidWsSecSoapXml);
                AssertWsSecRejects(dtdWsSec, wsSecOptions, "DOCTYPE in WS-Security SOAP envelope");
                break;

            case 7:
                // WS-Security Timestamp expiry (advance validation clock past +5m expiry)
                var expiredWsSecOpts = new WsSecuritySoapValidationOptions
                {
                    Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                    SignerTrustPolicy = b.TrustPolicy,
                    ReplayCache = new BoundedMemoryReplayCache(maxEntries: 64),
                    Limits = BoundedLimits,
                    TimeProvider = new FixedClock(FixedNow.AddMinutes(10)),
                    AllowedActions = [ActionUri],
                    AllowedRecipients = [ToUri],
                };
                AssertWsSecRejects(Encoding.UTF8.GetBytes(b.ValidWsSecSoapXml), expiredWsSecOpts, "Expired WS-Security Timestamp");
                break;

            case 8:
                // Tampered signed Body in WS-Security envelope
                byte[] tamperedBody = Encoding.UTF8.GetBytes(
                    b.ValidWsSecSoapXml.Replace("<Value>LEGIT</Value>", "<Value>ATTACKER</Value>", StringComparison.Ordinal));
                AssertWsSecRejects(tamperedBody, wsSecOptions, "Tampered WS-Security Body");
                break;

            case 9:
                // Stripped s:mustUnderstand="1" on wsse:Security
                byte[] noMu = Encoding.UTF8.GetBytes(
                    b.ValidXuaSoapXml.Replace("<wsse:Security s:mustUnderstand=\"1\">", "<wsse:Security>", StringComparison.Ordinal));
                AssertXuaRejects(xuaValidator, noMu, "Missing s:mustUnderstand on wsse:Security");
                break;

            case 10:
                // Raw fuzzed payload against XuaSamlAssertionValidator
                try
                {
                    _ = xuaValidator.Validate(input.Payload);
                }
                catch (Exception ex) when (IsExpectedSoapSecurityException(ex))
                {
                }
                break;

            default:
                // Raw fuzzed payload against WsSecuritySoapProtector
                byte[] rawPayload = input.Payload.ToArray();
                PipeFuzzTarget.RunAsyncBounded(async () =>
                {
                    try
                    {
                        using ValidatedSoapEnvelope _ = await WsSecuritySoapProtector.ValidateAsync(rawPayload, wsSecOptions).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (IsExpectedSoapSecurityException(ex))
                    {
                    }
                });
                break;
        }
    }

    private static void AssertXuaRejects(XuaSamlAssertionValidator validator, byte[] envelopeUtf8, string reason)
    {
        try
        {
            AuthenticatedXuaContext ctx = validator.Validate(envelopeUtf8);
            throw new FuzzOracleViolationException($"SOAP/XUA SECURITY BREACH ({reason}): validator accepted invalid assertion '{ctx.AssertionId}'!");
        }
        catch (Exception ex) when (IsExpectedSoapSecurityException(ex))
        {
        }
    }

    private static void AssertWsSecRejects(byte[] envelopeUtf8, WsSecuritySoapValidationOptions options, string reason)
    {
        PipeFuzzTarget.RunAsyncBounded(async () =>
        {
            try
            {
                using ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(envelopeUtf8, options).ConfigureAwait(false);
                throw new FuzzOracleViolationException($"SOAP/WS-SECURITY BREACH ({reason}): validator accepted invalid envelope!");
            }
            catch (Exception ex) when (IsExpectedSoapSecurityException(ex))
            {
            }
        });
    }

    private static bool IsExpectedSoapSecurityException(Exception ex) =>
        ex is XmlSecurityException
            or XmlProcessingException
            or System.Xml.XmlException
            or FormatException
            or InvalidDataException
            or InvalidOperationException
            or CryptographicException
            or ArgumentException;
}
