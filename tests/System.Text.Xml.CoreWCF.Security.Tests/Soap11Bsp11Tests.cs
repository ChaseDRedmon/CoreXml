using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.CoreWCF.Security;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Xml.Linq;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SystemTextXml.CoreWCF.Security.Tests;

public sealed class Soap11Bsp11Tests : IDisposable
{
    private const string Soap11Ns = "http://schemas.xmlsoap.org/soap/envelope/";
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsaNs = "http://www.w3.org/2005/08/addressing";
    private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string WsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private const string XmlDsigNs = "http://www.w3.org/2000/09/xmldsig#";
    private const string XmlEncNs = "http://www.w3.org/2001/04/xmlenc#";
    private const string DefaultEndpoint = "https://service.example.invalid/soap11";
    private const string DefaultAction = WsSecTestNames.EchoAction;
    private const string DefaultReplyAction = WsSecTestNames.EchoReplyAction;

    private static readonly DateTimeOffset FixedNow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly RSA _senderKey = RSA.Create(2048);
    private readonly RSA _serverKey = RSA.Create(2048);
    private readonly X509Certificate2 _senderCert;
    private readonly X509Certificate2 _serverCert;
    private readonly XmlSigningCredentials _senderCreds;
    private readonly XmlSigningCredentials _serverCreds;
    private readonly XmlEncryptionRecipient _serverRecipient;
    private readonly XmlEncryptionRecipient _senderRecipient;
    private readonly IXmlSignerTrustPolicy _senderTrust;
    private readonly IXmlSignerTrustPolicy _serverTrust;
    private readonly IXmlDecryptionKeyResolver _serverDecryptor;
    private readonly IXmlDecryptionKeyResolver _senderDecryptor;
    private readonly FixedTimeProvider _clock = new(FixedNow);

    public Soap11Bsp11Tests()
    {
        _senderCert = CreateSelfSignedCert(_senderKey, "CN=soap11-sender.example.invalid");
        _serverCert = CreateSelfSignedCert(_serverKey, "CN=soap11-server.example.invalid");
        _senderCreds = XmlSigningCredentials.FromRsa(_senderKey, _senderCert);
        _serverCreds = XmlSigningCredentials.FromRsa(_serverKey, _serverCert);
        _serverRecipient = XmlEncryptionRecipient.FromRsaPublicKey(_serverKey, certificate: _serverCert);
        _senderRecipient = XmlEncryptionRecipient.FromRsaPublicKey(_senderKey, certificate: _senderCert);
        _senderTrust = new PinnedCertificateTrustPolicy([_senderCert], _clock);
        _serverTrust = new PinnedCertificateTrustPolicy([_serverCert], _clock);
        _serverDecryptor = StaticRsaDecryptionKeyResolver.FromRsa(_serverKey, keyId: "server", certificate: _serverCert);
        _senderDecryptor = StaticRsaDecryptionKeyResolver.FromRsa(_senderKey, keyId: "sender", certificate: _senderCert);
    }

    public void Dispose()
    {
        _senderCert.Dispose();
        _serverCert.Dispose();
        _senderKey.Dispose();
        _serverKey.Dispose();
    }

    [Fact]
    public void ProfileDefaultsAndBuilders_PreserveSoap12DefaultsAndValidateFlags()
    {
        Assert.Equal(SoapEnvelopeVersions.Soap12, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1.AllowedSoapVersions);
        Assert.Equal(Bsp11ComplianceChecks.None, WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1.Bsp11Checks);
        Assert.Equal(SoapEnvelopeVersions.Soap12, WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1.AllowedSoapVersions);
        Assert.Equal(Bsp11ComplianceChecks.None, WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1.Bsp11Checks);

        var customCtor = new WsSecuritySoapProfile("custom/v1", WsSecurityProtectionMode.SignedOnly);
        Assert.Equal(SoapEnvelopeVersions.Soap12, customCtor.AllowedSoapVersions);
        Assert.Equal(Bsp11ComplianceChecks.None, customCtor.Bsp11Checks);

        Assert.Equal(SoapEnvelopeVersions.Soap11, WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1.AllowedSoapVersions);
        Assert.Equal(Bsp11ComplianceChecks.All, WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1.Bsp11Checks);
        Assert.Equal(SoapEnvelopeVersions.Soap11, WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1.AllowedSoapVersions);
        Assert.Equal(Bsp11ComplianceChecks.All, WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1.Bsp11Checks);

        const Bsp11ComplianceChecks expectedEncChecks =
            Bsp11ComplianceChecks.TimestampSingleAndUtc |
            Bsp11ComplianceChecks.MustUnderstandNumeric |
            Bsp11ComplianceChecks.TransformAndC14nAllowlist;
        Assert.Equal(SoapEnvelopeVersions.Soap11, WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1.AllowedSoapVersions);
        Assert.Equal(expectedEncChecks, WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1.Bsp11Checks);
        Assert.Equal(SoapEnvelopeVersions.Soap11, WsSecuritySoapProfile.Soap11ReplySignedAndEncryptedBodyV1.AllowedSoapVersions);
        Assert.Equal(expectedEncChecks, WsSecuritySoapProfile.Soap11ReplySignedAndEncryptedBodyV1.Bsp11Checks);

        WsSecuritySoapProfile extended = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signReplyToWhenPresent: true);
        Assert.Equal(SoapEnvelopeVersions.Soap11, extended.AllowedSoapVersions);
        Assert.Equal(Bsp11ComplianceChecks.All, extended.Bsp11Checks);
        Assert.True(extended.SignReplyToWhenPresent);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1.WithAllowedSoapVersions(default));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1.WithAllowedSoapVersions((SoapEnvelopeVersions)99));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1.WithBsp11Compliance((Bsp11ComplianceChecks)0x100));
    }

    [Fact]
    public async Task DefaultSoap12Profiles_StillRejectSoap11WithExactCode()
    {
        byte[] soap11 = BuildSoap11RequestEnvelope(messageId: "urn:uuid:11111111-1111-1111-1111-000000000001");

        foreach (WsSecuritySoapProfile profile in new[]
        {
            WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
        })
        {
            XmlSecurityException protectEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
                await WsSecuritySoapProtector.ProtectAsync(soap11, new WsSecuritySoapProtectionOptions
                {
                    Profile = profile,
                    SigningCredentials = _senderCreds,
                    EncryptionRecipient = _serverRecipient,
                    TimeProvider = _clock,
                }));
            Assert.Equal("STX_WSSEC_SOAP11_UNSUPPORTED", protectEx.FailureCode);

            XmlSecurityException validateEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
                await WsSecuritySoapProtector.ValidateAsync(soap11, new WsSecuritySoapValidationOptions
                {
                    Profile = profile,
                    SignerTrustPolicy = _senderTrust,
                    DecryptionKeyResolver = _serverDecryptor,
                    TimeProvider = _clock,
                }));
            Assert.Equal("STX_WSSEC_SOAP11_UNSUPPORTED", validateEx.FailureCode);
        }
    }

    [Fact]
    public async Task Soap11_SignedOnly_And_SignThenEncrypt_RoundTripSuccessfully()
    {
        byte[] plainRequest = BuildSoap11RequestEnvelope("urn:uuid:11111111-1111-1111-1111-000000000010");

        // SignedOnly
        byte[] signed = await WsSecuritySoapProtector.ProtectAsync(plainRequest, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
            SigningCredentials = _senderCreds,
            TimeProvider = _clock,
        });

        XDocument signedDoc = XDocument.Parse(Encoding.UTF8.GetString(signed));
        Assert.Equal(Soap11Ns, signedDoc.Root!.Name.NamespaceName);
        XElement secElem = signedDoc.Descendants(XName.Get("Security", WsseNs)).Single();
        Assert.Equal("1", secElem.Attribute(XName.Get("mustUnderstand", Soap11Ns))?.Value);
        Assert.Null(secElem.Attribute(XName.Get("mustUnderstand", Soap12Ns)));

        using (ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(signed, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
            SignerTrustPolicy = _senderTrust,
            TimeProvider = _clock,
        }, httpContentTypeAction: DefaultAction))
        {
            Assert.Equal(SoapEnvelopeVersions.Soap11, validated.Context.DetectedSoapVersion);
            Assert.True(validated.Context.SoapBodyIsProtected);
            Assert.False(validated.Context.WasEncrypted);
            Assert.Equal(DefaultAction, validated.Context.VerifiedAction);
            Assert.Equal(DefaultEndpoint, validated.Context.VerifiedTo);
            Assert.Equal("urn:uuid:11111111-1111-1111-1111-000000000010", validated.Context.VerifiedMessageId);
        }

        // SignThenEncrypt
        byte[] encrypted = await WsSecuritySoapProtector.ProtectAsync(plainRequest, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
            SigningCredentials = _senderCreds,
            EncryptionRecipient = _serverRecipient,
            TimeProvider = _clock,
        });

        Assert.DoesNotContain("PingPayload", Encoding.UTF8.GetString(encrypted), StringComparison.Ordinal);

        using (ValidatedSoapEnvelope validatedEnc = await WsSecuritySoapProtector.ValidateAsync(encrypted, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
            SignerTrustPolicy = _senderTrust,
            DecryptionKeyResolver = _serverDecryptor,
            TimeProvider = _clock,
        }, httpContentTypeAction: DefaultAction))
        {
            Assert.Equal(SoapEnvelopeVersions.Soap11, validatedEnc.Context.DetectedSoapVersion);
            Assert.True(validatedEnc.Context.SoapBodyIsProtected);
            Assert.True(validatedEnc.Context.WasEncrypted);
            Assert.Contains("PingPayload", Encoding.UTF8.GetString(validatedEnc.VerifiedBodyUtf8.Span), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Soap11_ReplyPresets_RoundTripSuccessfully()
    {
        byte[] plainReply = BuildSoap11ReplyEnvelope("urn:uuid:11111111-1111-1111-1111-000000000020");

        byte[] signedReply = await WsSecuritySoapProtector.ProtectAsync(plainReply, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1,
            SigningCredentials = _serverCreds,
            TimeProvider = _clock,
        });

        using (ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(signedReply, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1,
            SignerTrustPolicy = _serverTrust,
            TimeProvider = _clock,
        }))
        {
            Assert.Equal(SoapEnvelopeVersions.Soap11, validated.Context.DetectedSoapVersion);
            Assert.Equal(DefaultReplyAction, validated.Context.VerifiedAction);
            Assert.Equal("urn:uuid:11111111-1111-1111-1111-000000000020", validated.Context.VerifiedRelatesTo);
            Assert.False(validated.Context.WasEncrypted);
        }

        byte[] encryptedReply = await WsSecuritySoapProtector.ProtectAsync(plainReply, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap11ReplySignedAndEncryptedBodyV1,
            SigningCredentials = _serverCreds,
            EncryptionRecipient = _senderRecipient,
            TimeProvider = _clock,
        });

        using (ValidatedSoapEnvelope validatedEnc = await WsSecuritySoapProtector.ValidateAsync(encryptedReply, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap11ReplySignedAndEncryptedBodyV1,
            SignerTrustPolicy = _serverTrust,
            DecryptionKeyResolver = _senderDecryptor,
            TimeProvider = _clock,
        }))
        {
            Assert.Equal(SoapEnvelopeVersions.Soap11, validatedEnc.Context.DetectedSoapVersion);
            Assert.True(validatedEnc.Context.WasEncrypted);
        }
    }

    [Fact]
    public async Task DualMode_AcceptsSoap11AndSoap12_AndSoap11OnlyRejectsSoap12WithVersionMismatch()
    {
        WsSecuritySoapProfile dualProfile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11AndSoap12);

        byte[] soap11Protected = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:dual-11"),
            new WsSecuritySoapProtectionOptions { Profile = dualProfile, SigningCredentials = _senderCreds, TimeProvider = _clock });
        byte[] soap12Protected = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap12RequestEnvelope("urn:uuid:dual-12"),
            new WsSecuritySoapProtectionOptions { Profile = dualProfile, SigningCredentials = _senderCreds, TimeProvider = _clock });

        var replayCache = new BoundedMemoryReplayCache();
        using (ValidatedSoapEnvelope v11 = await WsSecuritySoapProtector.ValidateAsync(soap11Protected, new WsSecuritySoapValidationOptions
        {
            Profile = dualProfile,
            SignerTrustPolicy = _senderTrust,
            ReplayCache = replayCache,
            TimeProvider = _clock,
        }))
        {
            Assert.Equal(SoapEnvelopeVersions.Soap11, v11.Context.DetectedSoapVersion);
        }

        using (ValidatedSoapEnvelope v12 = await WsSecuritySoapProtector.ValidateAsync(soap12Protected, new WsSecuritySoapValidationOptions
        {
            Profile = dualProfile,
            SignerTrustPolicy = _senderTrust,
            ReplayCache = replayCache,
            TimeProvider = _clock,
        }))
        {
            Assert.Equal(SoapEnvelopeVersions.Soap12, v12.Context.DetectedSoapVersion);
        }

        // Soap11-only rejects SOAP 1.2 with STX_WSSEC_SOAP_VERSION_MISMATCH
        XmlSecurityException mismatchEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(soap12Protected, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_SOAP_VERSION_MISMATCH", mismatchEx.FailureCode);
    }

    [Fact]
    public async Task Soap11_ActorAndMustUnderstandRules_EnforcedStrictly()
    {
        const string actor = "http://schemas.xmlsoap.org/soap/actor/next";
        WsSecuritySoapProfile actorProfile = new WsSecuritySoapProfile(
            name: "stx-wssec-soap11-actor/v1",
            protectionMode: WsSecurityProtectionMode.SignedOnly,
            expectedSecurityHeaderRole: actor)
            .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11)
            .WithBsp11Compliance(Bsp11ComplianceChecks.All);

        byte[] protectedWithActor = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:actor-1"),
            new WsSecuritySoapProtectionOptions { Profile = actorProfile, SigningCredentials = _senderCreds, TimeProvider = _clock });

        XDocument doc = XDocument.Parse(Encoding.UTF8.GetString(protectedWithActor));
        XElement sec = doc.Descendants(XName.Get("Security", WsseNs)).Single();
        Assert.Equal(actor, sec.Attribute(XName.Get("actor", Soap11Ns))?.Value);
        Assert.Null(sec.Attribute(XName.Get("role", Soap12Ns)));

        using (ValidatedSoapEnvelope ok = await WsSecuritySoapProtector.ValidateAsync(protectedWithActor, new WsSecuritySoapValidationOptions
        {
            Profile = actorProfile,
            SignerTrustPolicy = _senderTrust,
            TimeProvider = _clock,
        }))
        {
            Assert.Equal(SoapEnvelopeVersions.Soap11, ok.Context.DetectedSoapVersion);
        }

        // Wrong actor rejected
        XmlSecurityException wrongActor = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(protectedWithActor, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_UNEXPECTED_SECURITY_ROLE", wrongActor.FailureCode);

        // mustUnderstand="true" rejected by BSP 1.1 MustUnderstandNumeric (R3209)
        byte[] muTrue = ReplaceAttributeValue(protectedWithActor, "Security", WsseNs, "mustUnderstand", Soap11Ns, "true");
        XmlSecurityException muTrueEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(muTrue, new WsSecuritySoapValidationOptions
            {
                Profile = actorProfile,
                SignerTrustPolicy = _senderTrust,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_BSP11_MUST_UNDERSTAND_NOT_NUMERIC", muTrueEx.FailureCode);

        // mustUnderstand="0" rejected by RequireMustUnderstand
        byte[] muZero = ReplaceAttributeValue(protectedWithActor, "Security", WsseNs, "mustUnderstand", Soap11Ns, "0");
        XmlSecurityException muZeroEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(muZero, new WsSecuritySoapValidationOptions
            {
                Profile = actorProfile,
                SignerTrustPolicy = _senderTrust,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_MUST_UNDERSTAND_REQUIRED", muZeroEx.FailureCode);

        // mustUnderstand="false" on sibling header rejected by BSP 1.1 R3209
        byte[] hdrMuFalse = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(protectedWithActor).Replace(
                "<a:Action ",
                "<a:Action s:mustUnderstand=\"false\" ",
                StringComparison.Ordinal));
        XmlSecurityException hdrMuEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(hdrMuFalse, new WsSecuritySoapValidationOptions
            {
                Profile = actorProfile,
                SignerTrustPolicy = _senderTrust,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_BSP11_MUST_UNDERSTAND_NOT_NUMERIC", hdrMuEx.FailureCode);
    }

    [Fact]
    public async Task Bsp11_ComplianceChecks_RejectViolations()
    {
        byte[] validSigned = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:bsp-1"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SigningCredentials = _senderCreds,
                TimeProvider = _clock,
            });

        // R3227: duplicate wsu:Timestamp
        string validXml = Encoding.UTF8.GetString(validSigned);
        int tsEnd = validXml.IndexOf("</wsu:Timestamp>", StringComparison.Ordinal) + "</wsu:Timestamp>".Length;
        byte[] dupTs = Encoding.UTF8.GetBytes(validXml.Insert(tsEnd, "<wsu:Timestamp wsu:Id=\"_dup_ts\"><wsu:Created>2026-06-15T12:00:00Z</wsu:Created><wsu:Expires>2026-06-15T12:05:00Z</wsu:Expires></wsu:Timestamp>"));
        XmlSecurityException dupTsEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await ValidateSoap11Async(dupTs));
        Assert.Equal("STX_WSSEC_DUPLICATE_TIMESTAMP", dupTsEx.FailureCode);

        // R3203: non-Z timezone offset (+00:00) on signed Timestamp
        byte[] offsetTsEnvelope = await SignCustomTimestampSoap11Async("2026-06-15T12:00:00.000+00:00", "2026-06-15T12:05:00.000Z");
        XmlSecurityException offsetEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await ValidateSoap11Async(offsetTsEnvelope));
        Assert.Equal("STX_WSSEC_BSP11_TIMESTAMP_NOT_UTC", offsetEx.FailureCode);

        // R3220: sub-millisecond fractional precision (>3 digits)
        byte[] subMsEnvelope = await SignCustomTimestampSoap11Async("2026-06-15T12:00:00.1234Z", "2026-06-15T12:05:00.000Z");
        XmlSecurityException subMsEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await ValidateSoap11Async(subMsEnvelope));
        Assert.Equal("STX_WSSEC_BSP11_TIMESTAMP_NOT_UTC", subMsEx.FailureCode);

        // Lowercase 'z' rejected under strict BSP 1.1 UTC
        byte[] lowerZEnvelope = await SignCustomTimestampSoap11Async("2026-06-15T12:00:00z", "2026-06-15T12:05:00Z");
        XmlSecurityException lowerZEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await ValidateSoap11Async(lowerZEnvelope));
        Assert.Equal("STX_WSSEC_BSP11_TIMESTAMP_NOT_UTC", lowerZEx.FailureCode);

        // R5423: non-Exc-C14N CanonicalizationMethod
        byte[] badC14n = Encoding.UTF8.GetBytes(validXml.Replace(
            "CanonicalizationMethod Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"",
            "CanonicalizationMethod Algorithm=\"http://www.w3.org/TR/2001/REC-xml-c14n-20010315\"",
            StringComparison.Ordinal));
        XmlSecurityException badC14nEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await ValidateSoap11Async(badC14n));
        Assert.Equal("STX_WSSEC_BSP11_C14N_NOT_ALLOWED", badC14nEx.FailureCode);

        // R5411: disallowed Transform (XSLT)
        byte[] badTransform = Encoding.UTF8.GetBytes(validXml.Replace(
            "Transform Algorithm=\"http://www.w3.org/2001/10/xml-exc-c14n#\"",
            "Transform Algorithm=\"http://www.w3.org/TR/1999/REC-xslt-19991116\"",
            StringComparison.Ordinal));
        XmlSecurityException badTransformEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await ValidateSoap11Async(badTransform));
        Assert.Equal("STX_WSSEC_BSP11_TRANSFORM_NOT_ALLOWED", badTransformEx.FailureCode);

        // R3063: SecurityTokenReference/Reference missing ValueType
        XDocument strDoc = XDocument.Parse(validXml, LoadOptions.PreserveWhitespace);
        XElement keyInfoElem = strDoc.Descendants(XName.Get("KeyInfo", XmlDsigNs)).Single();
        keyInfoElem.ReplaceNodes(
            new XElement(XName.Get("SecurityTokenReference", WsseNs),
                new XElement(XName.Get("Reference", WsseNs), new XAttribute("URI", "#tok1"))));
        byte[] badStrBytes = Encoding.UTF8.GetBytes(strDoc.ToString(SaveOptions.DisableFormatting));
        XmlSecurityException badStrEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await ValidateSoap11Async(badStrBytes));
        Assert.Equal("STX_WSSEC_BSP11_STR_VALUE_TYPE_REQUIRED", badStrEx.FailureCode);

        // R5426: EncryptedKey/ds:KeyInfo without wsse:SecurityTokenReference rejected when flag is enabled
        byte[] encrypted = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:bsp-enc-1"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
                SigningCredentials = _senderCreds,
                EncryptionRecipient = _serverRecipient,
                TimeProvider = _clock,
            });
        XmlSecurityException r5426Ex = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(encrypted, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1.WithBsp11Compliance(Bsp11ComplianceChecks.All),
                SignerTrustPolicy = _senderTrust,
                DecryptionKeyResolver = _serverDecryptor,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_BSP11_ENCRYPTED_KEY_STR_REQUIRED", r5426Ex.FailureCode);

        // R5426: EncryptedKey omitting <ds:KeyInfo> completely also rejected when flag is enabled
        XDocument noKeyInfoDoc = XDocument.Parse(Encoding.UTF8.GetString(encrypted), LoadOptions.PreserveWhitespace);
        XElement encKeyElem = noKeyInfoDoc.Descendants(XName.Get("EncryptedKey", XmlEncNs)).Single();
        encKeyElem.Elements(XName.Get("KeyInfo", XmlDsigNs)).Remove();
        byte[] noKeyInfoEnc = Encoding.UTF8.GetBytes(noKeyInfoDoc.ToString(SaveOptions.DisableFormatting));
        XmlSecurityException r5426MissingKeyInfoEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(noKeyInfoEnc, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1.WithBsp11Compliance(Bsp11ComplianceChecks.SecurityTokenReferenceValueType),
                SignerTrustPolicy = _senderTrust,
                DecryptionKeyResolver = _serverDecryptor,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_BSP11_ENCRYPTED_KEY_STR_REQUIRED", r5426MissingKeyInfoEx.FailureCode);
    }

    [Fact]
    public async Task Soap11_SecurityInvariants_RejectReplayXswAndWeakAlgorithms()
    {
        byte[] valid = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:sec-1"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SigningCredentials = _senderCreds,
                TimeProvider = _clock,
            });

        var replayCache = new BoundedMemoryReplayCache();
        using (await WsSecuritySoapProtector.ValidateAsync(valid, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
            SignerTrustPolicy = _senderTrust,
            ReplayCache = replayCache,
            TimeProvider = _clock,
        }))
        {
        }

        // Replay rejected
        XmlSecurityException replayEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(valid, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                ReplayCache = replayCache,
                TimeProvider = _clock,
            }));
        Assert.Equal("STX_WSSEC_REPLAY_DETECTED", replayEx.FailureCode);

        // XSW / body tampering rejected
        byte[] tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(valid).Replace("PingPayload", "EvilPayload", StringComparison.Ordinal));
        await Assert.ThrowsAsync<XmlSecurityException>(async () => await ValidateSoap11Async(tampered));

        // Weak SHA-1 SignatureMethod rejected
        byte[] sha1 = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(valid).Replace(
            "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256",
            "http://www.w3.org/2000/09/xmldsig#rsa-sha1",
            StringComparison.Ordinal));
        await Assert.ThrowsAsync<XmlSecurityException>(async () => await ValidateSoap11Async(sha1));

        // Weak AES-CBC & RSA-PKCS1-v1.5 rejected
        byte[] encrypted = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:sec-enc-1"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
                SigningCredentials = _senderCreds,
                EncryptionRecipient = _serverRecipient,
                TimeProvider = _clock,
            });
        string encXml = Encoding.UTF8.GetString(encrypted);
        byte[] aesCbc = Encoding.UTF8.GetBytes(encXml.Replace(
            "http://www.w3.org/2009/xmlenc11#aes256-gcm",
            "http://www.w3.org/2001/04/xmlenc#aes256-cbc",
            StringComparison.Ordinal));
        await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(aesCbc, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
                SignerTrustPolicy = _senderTrust,
                DecryptionKeyResolver = _serverDecryptor,
                TimeProvider = _clock,
            }));

        byte[] pkcs1 = Encoding.UTF8.GetBytes(encXml.Replace(
            "http://www.w3.org/2009/xmlenc11#rsa-oaep",
            "http://www.w3.org/2001/04/xmlenc#rsa-1_5",
            StringComparison.Ordinal));
        await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(pkcs1, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
                SignerTrustPolicy = _senderTrust,
                DecryptionKeyResolver = _serverDecryptor,
                TimeProvider = _clock,
            }));
    }

    [Fact]
    public async Task CoreWcfMiddleware_Soap11_EndToEnd_SoapAction_Faults_And_ResponseProtection()
    {
        var recorder = new WsSecRecorder();
        var auditEvents = new List<SoapSecurityAuditEvent>();
        var replayCache = new BoundedMemoryReplayCache();

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(recorder);
        builder.Services.AddTransient<WsSecDispatchService>();
        builder.Services.AddServiceModelServices();

        await using WebApplication app = builder.Build();

        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/soap11-signed", StringComparison.OrdinalIgnoreCase), branch =>
        {
            branch.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                ReplayCache = replayCache,
                TimeProvider = _clock,
                AuditCallback = auditEvents.Add,
                ResponseProtection = new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1,
                    SigningCredentials = _serverCreds,
                    TimeProvider = _clock,
                },
            });
        });

        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/soap11-enc", StringComparison.OrdinalIgnoreCase), branch =>
        {
            branch.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
                SignerTrustPolicy = _senderTrust,
                DecryptionKeyResolver = _serverDecryptor,
                ReplayCache = replayCache,
                TimeProvider = _clock,
                ResponseProtection = new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap11ReplySignedAndEncryptedBodyV1,
                    SigningCredentials = _serverCreds,
                    EncryptionRecipient = _senderRecipient,
                    TimeProvider = _clock,
                },
            });
        });

        app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/soap12-default", StringComparison.OrdinalIgnoreCase), branch =>
        {
            branch.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                ReplayCache = replayCache,
                TimeProvider = _clock,
                AuditCallback = auditEvents.Add,
            });
        });

        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var soap11Binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap11WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement());
            var soap12Binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement());

            services.AddService<WsSecDispatchService>();
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecGeneratedService>(soap11Binding, "/soap11-signed");
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecGeneratedService>(soap11Binding, "/soap11-enc");
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecGeneratedService>(soap12Binding, "/soap12-default");
        });

        await app.StartAsync();
        try
        {
            string baseUrl = app.Urls.Single();
            using var http = new HttpClient();
            string bodyXml = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);

            // 1. Quoted SOAPAction accepted + signed SOAP 1.1 response validated
            recorder.Reset();
            byte[] req1 = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap11RequestEnvelope("urn:uuid:e2e-11-1", baseUrl + "/soap11-signed", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (HttpResponseMessage resp1 = await PostSoap11Async(http, baseUrl + "/soap11-signed", req1, $"\"{DefaultAction}\""))
            {
                Assert.Equal(HttpStatusCode.OK, resp1.StatusCode);
                Assert.Equal("text/xml", resp1.Content.Headers.ContentType?.MediaType);
                byte[] respBytes = await resp1.Content.ReadAsByteArrayAsync();
                using ValidatedSoapEnvelope verifiedResp = await WsSecuritySoapProtector.ValidateAsync(respBytes, new WsSecuritySoapValidationOptions
                {
                    Profile = WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1,
                    SignerTrustPolicy = _serverTrust,
                    TimeProvider = _clock,
                });
                Assert.Equal(SoapEnvelopeVersions.Soap11, verifiedResp.Context.DetectedSoapVersion);
                Assert.Equal(1, recorder.Calls);
                Assert.True(recorder.LastBodyWasProtected);
            }

            // 2. Unquoted SOAPAction accepted
            recorder.Reset();
            byte[] req2 = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap11RequestEnvelope("urn:uuid:e2e-11-2", baseUrl + "/soap11-signed", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (HttpResponseMessage resp2 = await PostSoap11Async(http, baseUrl + "/soap11-signed", req2, DefaultAction))
            {
                Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
                Assert.Equal(1, recorder.Calls);
            }

            // 3. Mismatched SOAPAction rejected with SOAP 1.1 fault (text/xml, faultcode wsse:FailedAuthentication)
            recorder.Reset();
            byte[] req3 = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap11RequestEnvelope("urn:uuid:e2e-11-3", baseUrl + "/soap11-signed", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (HttpResponseMessage resp3 = await PostSoap11Async(http, baseUrl + "/soap11-signed", req3, "\"urn:wrong:action\""))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, resp3.StatusCode);
                Assert.Equal("text/xml", resp3.Content.Headers.ContentType?.MediaType);
                XDocument faultDoc = XDocument.Parse(await resp3.Content.ReadAsStringAsync());
                Assert.Equal(Soap11Ns, faultDoc.Root!.Name.NamespaceName);
                Assert.Equal("wsse:FailedAuthentication", faultDoc.Descendants("faultcode").Single().Value);
                Assert.NotNull(faultDoc.Descendants("faultstring").SingleOrDefault());
                Assert.NotNull(faultDoc.Descendants("detail").SingleOrDefault());
                Assert.Equal(0, recorder.Calls);
            }

            // 4. SignThenEncrypt SOAP 1.1 end-to-end with encrypted response
            recorder.Reset();
            byte[] req4 = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap11RequestEnvelope("urn:uuid:e2e-11-4", baseUrl + "/soap11-enc", bodyXml),
                new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap11SignedAndEncryptedBodyV1,
                    SigningCredentials = _senderCreds,
                    EncryptionRecipient = _serverRecipient,
                    TimeProvider = _clock,
                });
            using (HttpResponseMessage resp4 = await PostSoap11Async(http, baseUrl + "/soap11-enc", req4, $"\"{DefaultAction}\""))
            {
                Assert.Equal(HttpStatusCode.OK, resp4.StatusCode);
                byte[] respBytes = await resp4.Content.ReadAsByteArrayAsync();
                using ValidatedSoapEnvelope verifiedResp = await WsSecuritySoapProtector.ValidateAsync(respBytes, new WsSecuritySoapValidationOptions
                {
                    Profile = WsSecuritySoapProfile.Soap11ReplySignedAndEncryptedBodyV1,
                    SignerTrustPolicy = _serverTrust,
                    DecryptionKeyResolver = _senderDecryptor,
                    TimeProvider = _clock,
                });
                Assert.True(verifiedResp.Context.WasEncrypted);
                Assert.Equal(SoapEnvelopeVersions.Soap11, verifiedResp.Context.DetectedSoapVersion);
                Assert.Equal(1, recorder.Calls);
                Assert.True(recorder.LastWasEncrypted);
            }

            // 5. SOAP 1.2 request arriving at SOAP 1.1-only endpoint returns soap:VersionMismatch Fault
            recorder.Reset();
            byte[] soap12Req = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap12RequestEnvelope("urn:uuid:e2e-12-at-11", baseUrl + "/soap11-signed", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (var content = new ByteArrayContent(soap12Req))
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
                using HttpResponseMessage resp5 = await http.PostAsync(baseUrl + "/soap11-signed", content);
                Assert.Equal(HttpStatusCode.BadRequest, resp5.StatusCode);
                Assert.Equal("text/xml", resp5.Content.Headers.ContentType?.MediaType);
                XDocument faultDoc = XDocument.Parse(await resp5.Content.ReadAsStringAsync());
                Assert.Equal(Soap11Ns, faultDoc.Root!.Name.NamespaceName);
                Assert.Equal("soap:VersionMismatch", faultDoc.Descendants("faultcode").Single().Value);
                Assert.Equal(0, recorder.Calls);
            }

            // 6. SOAP 1.1 request arriving at default SOAP 1.2 endpoint still rejected with STX_WSSEC_SOAP11_UNSUPPORTED
            recorder.Reset();
            auditEvents.Clear();
            byte[] soap11AtDefault = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap11RequestEnvelope("urn:uuid:e2e-11-at-12", baseUrl + "/soap12-default", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (HttpResponseMessage resp6 = await PostSoap11Async(http, baseUrl + "/soap12-default", soap11AtDefault, $"\"{DefaultAction}\""))
            {
                Assert.Equal(HttpStatusCode.BadRequest, resp6.StatusCode);
                Assert.Equal("application/soap+xml", resp6.Content.Headers.ContentType?.MediaType);
                Assert.Equal(0, recorder.Calls);
                Assert.Contains(auditEvents, e => string.Equals(e.FailureCode, "STX_WSSEC_SOAP11_UNSUPPORTED", StringComparison.Ordinal));
            }

            // 7. SOAP 1.1-only with non-text/xml Content-Type still enforces SOAPAction and emits SOAP 1.1 fault
            recorder.Reset();
            byte[] req7 = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap11RequestEnvelope("urn:uuid:e2e-11-nontx-1", baseUrl + "/soap11-signed", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (HttpResponseMessage resp7 = await PostWithMediaTypeAsync(http, baseUrl + "/soap11-signed", req7, "application/soap+xml", ["\"urn:wrong:action\""]))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, resp7.StatusCode);
                Assert.Equal("text/xml", resp7.Content.Headers.ContentType?.MediaType);
                XDocument faultDoc = XDocument.Parse(await resp7.Content.ReadAsStringAsync());
                Assert.Equal(Soap11Ns, faultDoc.Root!.Name.NamespaceName);
                Assert.Equal("wsse:FailedAuthentication", faultDoc.Descendants("faultcode").Single().Value);
                Assert.Equal(0, recorder.Calls);
            }

            // 8. SOAP 1.1-only with application/xml Content-Type rejects duplicate SOAPAction with SOAP 1.1 fault
            recorder.Reset();
            using (HttpResponseMessage resp8 = await PostWithMediaTypeAsync(http, baseUrl + "/soap11-signed", req7, "application/xml", [$"\"{DefaultAction}\"", $"\"{DefaultAction}\""]))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, resp8.StatusCode);
                Assert.Equal("text/xml", resp8.Content.Headers.ContentType?.MediaType);
                XDocument faultDoc = XDocument.Parse(await resp8.Content.ReadAsStringAsync());
                Assert.Equal(Soap11Ns, faultDoc.Root!.Name.NamespaceName);
                Assert.Equal(0, recorder.Calls);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task CoreWcfMiddleware_DualMode_EnforcesSoapActionAndFaultVersionRegardlessOfContentType()
    {
        var recorder = new WsSecRecorder();
        var replayCache = new BoundedMemoryReplayCache();
        WsSecuritySoapProfile dualProfile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithAllowedSoapVersions(SoapEnvelopeVersions.Soap11AndSoap12);

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton(recorder);
        builder.Services.AddTransient<WsSecDispatchService>();
        builder.Services.AddServiceModelServices();

        await using WebApplication app = builder.Build();
        app.UseSystemTextXmlWsSecurity(new WsSecuritySoapValidationOptions
        {
            Profile = dualProfile,
            SignerTrustPolicy = _senderTrust,
            ReplayCache = replayCache,
            TimeProvider = _clock,
        });

        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var soap11Binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap11WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement());
            var soap12Binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement());
            services.AddService<WsSecDispatchService>();
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecGeneratedService>(soap11Binding, "/dual-11");
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecGeneratedService>(soap12Binding, "/dual-12");
        });

        await app.StartAsync();
        try
        {
            string baseUrl = app.Urls.Single();
            using var http = new HttpClient();
            string bodyXml = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);

            // SOAP 1.1 envelope disguised with application/soap+xml (no action=) + mismatched SOAPAction -> SOAP 1.1 fault
            byte[] s11 = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap11RequestEnvelope("urn:uuid:dual-mw-11-bad", baseUrl + "/dual-11", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = dualProfile, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (HttpResponseMessage r1 = await PostWithMediaTypeAsync(http, baseUrl + "/dual-11", s11, "application/soap+xml", ["\"urn:wrong:action\""]))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, r1.StatusCode);
                Assert.Equal("text/xml", r1.Content.Headers.ContentType?.MediaType);
                XDocument faultDoc = XDocument.Parse(await r1.Content.ReadAsStringAsync());
                Assert.Equal(Soap11Ns, faultDoc.Root!.Name.NamespaceName);
                Assert.Equal("wsse:FailedAuthentication", faultDoc.Descendants("faultcode").Single().Value);
                Assert.Equal(0, recorder.Calls);
            }

            // SOAP 1.1 envelope disguised with application/xml + duplicate SOAPAction -> SOAP 1.1 fault
            using (HttpResponseMessage r2 = await PostWithMediaTypeAsync(http, baseUrl + "/dual-11", s11, "application/xml", [$"\"{DefaultAction}\"", $"\"{DefaultAction}\""]))
            {
                Assert.Equal(HttpStatusCode.Unauthorized, r2.StatusCode);
                Assert.Equal("text/xml", r2.Content.Headers.ContentType?.MediaType);
                XDocument faultDoc = XDocument.Parse(await r2.Content.ReadAsStringAsync());
                Assert.Equal(Soap11Ns, faultDoc.Root!.Name.NamespaceName);
                Assert.Equal(0, recorder.Calls);
            }

            // SOAP 1.2 envelope with mismatched Content-Type action -> SOAP 1.2 fault
            byte[] s12 = await WsSecuritySoapProtector.ProtectAsync(
                BuildSoap12RequestEnvelope("urn:uuid:dual-mw-12-bad", baseUrl + "/dual-12", bodyXml),
                new WsSecuritySoapProtectionOptions { Profile = dualProfile, SigningCredentials = _senderCreds, TimeProvider = _clock });
            using (var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/dual-12") { Content = new ByteArrayContent(s12) })
            {
                var ct = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
                ct.Parameters.Add(new NameValueHeaderValue("action", "\"urn:wrong:action\""));
                req.Content.Headers.ContentType = ct;
                using HttpResponseMessage r3 = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.Unauthorized, r3.StatusCode);
                Assert.Equal("application/soap+xml", r3.Content.Headers.ContentType?.MediaType);
                Assert.Equal(0, recorder.Calls);
            }

            // Legitimate SOAP 1.1 envelope succeeds
            using (HttpResponseMessage r4 = await PostSoap11Async(http, baseUrl + "/dual-11", s11, $"\"{DefaultAction}\""))
            {
                Assert.Equal(HttpStatusCode.OK, r4.StatusCode);
                Assert.Equal(1, recorder.Calls);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Soap11_CreateDispatchEnvelope_PreservesSoap11Namespace_StripsUntrustedXmlnsAndComments_AndCanonicalizesSecurityHeader()
    {
        byte[] plainRequest = Encoding.UTF8.GetBytes(
            $"<env:Envelope xmlns:env=\"{Soap11Ns}\" xmlns:a=\"{WsaNs}\" xmlns:ext=\"urn:trusted-or-unused\">" +
            $"<env:Header>" +
            $"<a:Action env:mustUnderstand=\"1\">{DefaultAction}</a:Action>" +
            $"<a:To env:mustUnderstand=\"1\">{DefaultEndpoint}</a:To>" +
            $"<a:MessageID>urn:uuid:soap11-m06-msg</a:MessageID>" +
            $"</env:Header>" +
            $"<env:Body><Payload xmlns=\"urn:example:p\">hello</Payload></env:Body>" +
            $"</env:Envelope>");

        byte[] signed = await WsSecuritySoapProtector.ProtectAsync(
            plainRequest,
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SigningCredentials = _senderCreds,
                TimeProvider = _clock,
            });

        string tampered = Encoding.UTF8.GetString(signed)
            .Replace("xmlns:ext=\"urn:trusted-or-unused\"", "xmlns:ext=\"urn:attacker-hijack\"", StringComparison.Ordinal)
            .Replace("hello</Payload>", "<!--smuggled-body-->hello</Payload>", StringComparison.Ordinal)
            .Replace($"{DefaultAction}</a:Action>", $"<!--smuggled-hdr-->{DefaultAction}</a:Action>", StringComparison.Ordinal);

        using ValidatedSoapEnvelope validated = await ValidateSoap11Async(Encoding.UTF8.GetBytes(tampered));

        string stripped = Encoding.UTF8.GetString(validated.CreateDispatchEnvelopeUtf8(stripVerifiedSecurityHeader: true));
        XDocument strippedDoc = XDocument.Parse(stripped);
        Assert.Equal(Soap11Ns, strippedDoc.Root!.Name.NamespaceName);
        Assert.DoesNotContain(Soap12Ns, stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("urn:attacker-hijack", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns:ext", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-body", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-hdr", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("<!--", stripped, StringComparison.Ordinal);
        Assert.Null(strippedDoc.Descendants(XName.Get("Security", WsseNs)).FirstOrDefault());
        Assert.Contains("hello", stripped, StringComparison.Ordinal);

        string withSec = Encoding.UTF8.GetString(validated.CreateDispatchEnvelopeUtf8(stripVerifiedSecurityHeader: false));
        XDocument withSecDoc = XDocument.Parse(withSec);
        Assert.Equal(Soap11Ns, withSecDoc.Root!.Name.NamespaceName);
        Assert.DoesNotContain(Soap12Ns, withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("urn:attacker-hijack", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns:ext", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-body", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-hdr", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("<!--", withSec, StringComparison.Ordinal);
        Assert.NotNull(withSecDoc.Descendants(XName.Get("Security", WsseNs)).SingleOrDefault());
    }

    [Fact]
    public async Task Soap11_ResponseProtectionFailure_WritesPrivacySafeSoap11FaultAndAudit()
    {
        // 1. Response buffer overflow on SOAP 1.1 request -> 413 SOAP 1.1 fault + response-protection audit
        byte[] req1 = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:soap11-m05a-overflow"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SigningCredentials = _senderCreds,
                TimeProvider = _clock,
            });

        var audits = new List<SoapSecurityAuditEvent>();
        var overflowMiddleware = new WsSecuritySoapMiddleware(
            async ctx =>
            {
                ctx.Response.ContentType = "text/xml; charset=utf-8";
                byte[] oversized = Encoding.UTF8.GetBytes(
                    $"<s:Envelope xmlns:s=\"{Soap11Ns}\"><s:Body><Big>{new string('X', 2048)}</Big></s:Body></s:Envelope>");
                await ctx.Response.Body.WriteAsync(oversized);
            },
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = _clock,
                AuditCallback = audits.Add,
                ResponseProtection = new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1,
                    SigningCredentials = _serverCreds,
                    Limits = new XmlSecurityLimits { MaxInputBytes = 1024 },
                    TimeProvider = _clock,
                },
            });

        var overflowCtx = new DefaultHttpContext();
        overflowCtx.Request.Method = HttpMethods.Post;
        overflowCtx.Request.Path = "/soap11";
        overflowCtx.Request.ContentType = "text/xml; charset=utf-8";
        overflowCtx.Request.Headers["SOAPAction"] = $"\"{DefaultAction}\"";
        overflowCtx.Request.Body = new MemoryStream(req1);
        var overflowRespBody = new MemoryStream();
        overflowCtx.Response.Body = overflowRespBody;

        await overflowMiddleware.InvokeAsync(overflowCtx);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, overflowCtx.Response.StatusCode);
        Assert.StartsWith("text/xml", overflowCtx.Response.ContentType, StringComparison.OrdinalIgnoreCase);
        string overflowFaultXml = Encoding.UTF8.GetString(overflowRespBody.ToArray());
        XDocument overflowFaultDoc = XDocument.Parse(overflowFaultXml);
        Assert.Equal(Soap11Ns, overflowFaultDoc.Root!.Name.NamespaceName);
        Assert.Equal("wsse:InvalidSecurity", overflowFaultDoc.Descendants("faultcode").Single().Value);
        Assert.Equal("STX_WSSEC_LIMIT_EXCEEDED", overflowFaultDoc.Descendants("detail").Single().Value);
        Assert.DoesNotContain("XXXX", overflowFaultXml, StringComparison.Ordinal);
        Assert.Contains(audits, a =>
            !a.Succeeded &&
            string.Equals(a.Stage, "response-protection", StringComparison.Ordinal) &&
            a.FailureKind == XmlSecurityFailureKind.LimitExceeded &&
            string.Equals(a.FailureCode, "STX_SEC_LIMIT_INPUT_BYTES", StringComparison.Ordinal));

        // 2. Response ProtectAsync failure (missing required wsa:Action on SOAP 1.1 reply) -> 400 SOAP 1.1 fault + response-protection audit
        audits.Clear();
        byte[] req2 = await WsSecuritySoapProtector.ProtectAsync(
            BuildSoap11RequestEnvelope("urn:uuid:soap11-m05a-protect-fail"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SigningCredentials = _senderCreds,
                TimeProvider = _clock,
            });

        var protectFailMiddleware = new WsSecuritySoapMiddleware(
            async ctx =>
            {
                ctx.Response.ContentType = "text/xml; charset=utf-8";
                byte[] badReply = Encoding.UTF8.GetBytes(
                    $"<s:Envelope xmlns:s=\"{Soap11Ns}\"><s:Body><Secret>do-not-leak</Secret></s:Body></s:Envelope>");
                await ctx.Response.Body.WriteAsync(badReply);
            },
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
                SignerTrustPolicy = _senderTrust,
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = _clock,
                AuditCallback = audits.Add,
                ResponseProtection = new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap11ReplySignedBodyAndTimestampV1,
                    SigningCredentials = _serverCreds,
                    TimeProvider = _clock,
                },
            });

        var failCtx = new DefaultHttpContext();
        failCtx.Request.Method = HttpMethods.Post;
        failCtx.Request.Path = "/soap11";
        failCtx.Request.ContentType = "text/xml; charset=utf-8";
        failCtx.Request.Headers["SOAPAction"] = $"\"{DefaultAction}\"";
        failCtx.Request.Body = new MemoryStream(req2);
        var failRespBody = new MemoryStream();
        failCtx.Response.Body = failRespBody;

        await protectFailMiddleware.InvokeAsync(failCtx);

        Assert.Equal(StatusCodes.Status400BadRequest, failCtx.Response.StatusCode);
        Assert.StartsWith("text/xml", failCtx.Response.ContentType, StringComparison.OrdinalIgnoreCase);
        string failFaultXml = Encoding.UTF8.GetString(failRespBody.ToArray());
        XDocument failFaultDoc = XDocument.Parse(failFaultXml);
        Assert.Equal(Soap11Ns, failFaultDoc.Root!.Name.NamespaceName);
        Assert.Equal("wsse:InvalidSecurity", failFaultDoc.Descendants("faultcode").Single().Value);
        Assert.DoesNotContain("do-not-leak", failFaultXml, StringComparison.Ordinal);
        Assert.Contains(audits, a =>
            !a.Succeeded &&
            string.Equals(a.Stage, "response-protection", StringComparison.Ordinal) &&
            a.FailureKind == XmlSecurityFailureKind.ProfileMismatch);
    }

    private ValueTask<ValidatedSoapEnvelope> ValidateSoap11Async(byte[] envelope) =>
        WsSecuritySoapProtector.ValidateAsync(envelope, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap11SignedBodyAndTimestampV1,
            SignerTrustPolicy = _senderTrust,
            TimeProvider = _clock,
        });

    private async Task<byte[]> SignCustomTimestampSoap11Async(string createdText, string expiresText)
    {
        byte[] unsigned = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap11Ns}\" xmlns:a=\"{WsaNs}\" xmlns:wsse=\"{WsseNs}\" xmlns:wsu=\"{WsuNs}\">" +
            $"<s:Header>" +
            $"<a:Action wsu:Id=\"_a\">{DefaultAction}</a:Action>" +
            $"<a:To wsu:Id=\"_to\">{DefaultEndpoint}</a:To>" +
            $"<a:MessageID wsu:Id=\"_mid\">urn:uuid:custom-ts-{Guid.NewGuid():N}</a:MessageID>" +
            $"<wsse:Security s:mustUnderstand=\"1\">" +
            $"<wsu:Timestamp wsu:Id=\"_ts\"><wsu:Created>{createdText}</wsu:Created><wsu:Expires>{expiresText}</wsu:Expires></wsu:Timestamp>" +
            $"</wsse:Security>" +
            $"</s:Header>" +
            $"<s:Body wsu:Id=\"_body\"><Ping xmlns=\"urn:example:wssec:service\">PingPayload</Ping></s:Body>" +
            $"</s:Envelope>");

        var env = new XmlExpandedName("Envelope", Soap11Ns);
        var hdr = new XmlExpandedName("Header", Soap11Ns);
        var sec = new XmlExpandedName("Security", WsseNs);
        XmlTargetSelector[] targets =
        [
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Timestamp", WsuNs), XmlIdAttributeRule.WsuId, [env, hdr, sec]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", Soap11Ns), XmlIdAttributeRule.WsuId, [env]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Action", WsaNs), XmlIdAttributeRule.WsuId, [env, hdr]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("To", WsaNs), XmlIdAttributeRule.WsuId, [env, hdr]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("MessageID", WsaNs), XmlIdAttributeRule.WsuId, [env, hdr]),
        ];
        return await XmlStreamingSignature.SignMultiReferenceAsync(
            unsigned,
            targets,
            XmlTargetSelector.ForElement(sec, [env, hdr]),
            _senderCreds,
            detachedResources: null,
            new XmlSigningOptions { Profile = WsSecuritySoapProfile.WsSecuritySignatureRsaSha256V1 });
    }

    private static byte[] BuildSoap11RequestEnvelope(string messageId, string to = DefaultEndpoint, string bodyXml = "<Ping xmlns=\"urn:example:wssec:service\">PingPayload</Ping>") =>
        Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap11Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header>" +
            $"<a:Action>{DefaultAction}</a:Action>" +
            $"<a:To>{to}</a:To>" +
            $"<a:MessageID>{messageId}</a:MessageID>" +
            $"</s:Header>" +
            $"<s:Body>{bodyXml}</s:Body>" +
            $"</s:Envelope>");

    private static byte[] BuildSoap12RequestEnvelope(string messageId, string to = DefaultEndpoint, string bodyXml = "<Ping xmlns=\"urn:example:wssec:service\">PingPayload</Ping>") =>
        Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap12Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header>" +
            $"<a:Action>{DefaultAction}</a:Action>" +
            $"<a:To>{to}</a:To>" +
            $"<a:MessageID>{messageId}</a:MessageID>" +
            $"</s:Header>" +
            $"<s:Body>{bodyXml}</s:Body>" +
            $"</s:Envelope>");

    private static byte[] BuildSoap11ReplyEnvelope(string relatesTo) =>
        Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap11Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header>" +
            $"<a:Action>{DefaultReplyAction}</a:Action>" +
            $"<a:RelatesTo>{relatesTo}</a:RelatesTo>" +
            $"</s:Header>" +
            $"<s:Body><EchoReceipt xmlns=\"urn:example:wssec:service\">ok</EchoReceipt></s:Body>" +
            $"</s:Envelope>");

    private static byte[] ReplaceAttributeValue(byte[] xml, string elemLocal, string elemNs, string attrLocal, string attrNs, string newValue)
    {
        XDocument doc = XDocument.Parse(Encoding.UTF8.GetString(xml), LoadOptions.PreserveWhitespace);
        XElement elem = doc.Descendants(XName.Get(elemLocal, elemNs)).Single();
        elem.SetAttributeValue(XName.Get(attrLocal, attrNs), newValue);
        return Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting));
    }

    private static async Task<HttpResponseMessage> PostSoap11Async(HttpClient http, string url, byte[] body, string soapActionHeader)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(body),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
        req.Headers.TryAddWithoutValidation("SOAPAction", soapActionHeader);
        return await http.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> PostWithMediaTypeAsync(
        HttpClient http,
        string url,
        byte[] body,
        string mediaType,
        string[] soapActionHeaders)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(body),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType) { CharSet = "utf-8" };
        foreach (string action in soapActionHeaders)
            req.Headers.TryAddWithoutValidation("SOAPAction", action);
        return await http.SendAsync(req);
    }

    private static X509Certificate2 CreateSelfSignedCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return req.CreateSelfSigned(FixedNow.AddDays(-1), FixedNow.AddDays(30));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
