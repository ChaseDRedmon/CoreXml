// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CoreXml;
using CoreXml.CoreWCF.Security;
using CoreXml.Cryptography;
using System.Xml;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.CoreWCF.Security.Tests;

public sealed class WsSecurityAndXuaHardeningTests : IDisposable
{
    private const string Soap11Ns = "http://schemas.xmlsoap.org/soap/envelope/";
    private const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    private const string WsaNs = "http://www.w3.org/2005/08/addressing";
    private const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    private const string WsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
    private const string Saml2Ns = "urn:oasis:names:tc:SAML:2.0:assertion";
    private const string Issuer = "https://idp.hardening.invalid/xua";
    private const string Audience = "https://sp.hardening.invalid/xds";
    private const string EchoAction = "urn:example:hardening/Echo";
    private const string EndpointTo = "https://sp.hardening.invalid/service";

    private static readonly DateTimeOffset FixedNow = new(2026, 4, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly RSA _idpRsa;
    private readonly X509Certificate2 _idpCert;
    private readonly RSA _clientRsa;
    private readonly X509Certificate2 _clientCertA;
    private readonly X509Certificate2 _clientCertBSameKey;
    private readonly RSA _otherRsa;
    private readonly X509Certificate2 _otherCert;

    public WsSecurityAndXuaHardeningTests()
    {
        _idpRsa = RSA.Create(2048);
        _idpCert = CreateCert(_idpRsa, "CN=idp.hardening.invalid");
        _clientRsa = RSA.Create(2048);
        _clientCertA = CreateCert(_clientRsa, "CN=client-a.hardening.invalid");
        // Second certificate with the EXACT SAME public key as _clientCertA, but different subject/serial/thumbprint!
        _clientCertBSameKey = CreateCert(_clientRsa, "CN=client-b-rotated.hardening.invalid");
        _otherRsa = RSA.Create(2048);
        _otherCert = CreateCert(_otherRsa, "CN=other-untrusted.hardening.invalid");
    }

    public void Dispose()
    {
        _idpCert.Dispose();
        _idpRsa.Dispose();
        _clientCertA.Dispose();
        _clientCertBSameKey.Dispose();
        _clientRsa.Dispose();
        _otherCert.Dispose();
        _otherRsa.Dispose();
    }

    private static X509Certificate2 CreateCert(RSA rsa, string subject)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, critical: false));
        using X509Certificate2 ephemeral = req.CreateSelfSigned(FixedNow.AddDays(-2), FixedNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), password: null);
    }

    private static string IsoUtc(DateTimeOffset dt) =>
        dt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static async Task<byte[]> SignCustomTimestampSoap12Async(
        X509Certificate2 signerCert,
        string timestampInnerXml,
        string? messageId = null,
        string extraSecurityInner = "")
    {
        string mid = messageId ?? "urn:uuid:" + Guid.NewGuid().ToString("D");
        string envelope = $"""
            <s:Envelope xmlns:s="{Soap12Ns}" xmlns:a="{WsaNs}" xmlns:wsse="{WsseNs}" xmlns:wsu="{WsuNs}">
              <s:Header>
                <a:Action s:mustUnderstand="1" wsu:Id="_act_1">{EchoAction}</a:Action>
                <a:To s:mustUnderstand="1" wsu:Id="_to_1">{EndpointTo}</a:To>
                <a:MessageID wsu:Id="_mid_1">{mid}</a:MessageID>
                <wsse:Security s:mustUnderstand="1">
                  <wsu:Timestamp wsu:Id="_ts_1">{timestampInnerXml}</wsu:Timestamp>
                  {extraSecurityInner}
                </wsse:Security>
              </s:Header>
              <s:Body wsu:Id="_body_1"><Ping xmlns="urn:example:ping">ok</Ping></s:Body>
            </s:Envelope>
            """;

        var envName = new XmlExpandedName("Envelope", Soap12Ns);
        var hdrName = new XmlExpandedName("Header", Soap12Ns);
        var secName = new XmlExpandedName("Security", WsseNs);

        XmlTargetSelector[] targets =
        [
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Timestamp", WsuNs), XmlIdAttributeRule.WsuId, [envName, hdrName, secName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", Soap12Ns), XmlIdAttributeRule.WsuId, [envName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Action", WsaNs), XmlIdAttributeRule.WsuId, [envName, hdrName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("To", WsaNs), XmlIdAttributeRule.WsuId, [envName, hdrName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("MessageID", WsaNs), XmlIdAttributeRule.WsuId, [envName, hdrName]),
        ];

        return await XmlStreamingSignature.SignMultiReferenceAsync(
            Encoding.UTF8.GetBytes(envelope),
            targets,
            XmlTargetSelector.ForElement(secName, [envName, hdrName]),
            XmlSigningCredentials.FromCertificate(signerCert),
            detachedResources: null,
            new XmlSigningOptions { Profile = WsSecuritySoapProfile.WsSecuritySignatureRsaSha256V1 });
    }

    private WsSecuritySoapValidationOptions MakeWsSecValidationOptions(
        DateTimeOffset nowUtc,
        TimeSpan? clockSkew = null,
        WsSecuritySoapProfile? profile = null) =>
        new()
        {
            Profile = profile ?? WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(nowUtc)),
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(nowUtc),
            ClockSkew = clockSkew ?? TimeSpan.FromMinutes(2),
        };

    // =========================================================================
    // 1. WS-Security 1.1.1 Timestamp / Skew / Protocol Hardening
    // =========================================================================

    [Test]
    public async Task WsSecurityTimestamp_ClockSkewBoundaries_AcceptsWithinSkewAndRejectsOutside()
    {
        TimeSpan skew = TimeSpan.FromMinutes(2);

        // 1. Created at exactly +skew (now + 2m) -> ACCEPTED
        byte[] createdAtPlusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(2))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(7))}</wsu:Expires>");
        using (ValidatedSoapEnvelope ok1 = await WsSecuritySoapProtector.ValidateAsync(createdAtPlusSkew, MakeWsSecValidationOptions(FixedNow, skew)))
        {
            ok1.Context.TimestampCreatedUtc.ShouldBe(FixedNow.AddMinutes(2));
        }

        // 2. Created at +(skew + 1s) -> REJECTED (CXML_WSSEC_TIMESTAMP_FUTURE)
        byte[] createdPastPlusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(2).AddSeconds(1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(7))}</wsu:Expires>");
        XmlSecurityException futureEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(createdPastPlusSkew, MakeWsSecValidationOptions(FixedNow, skew)));
        futureEx.FailureCode.ShouldBe("CXML_WSSEC_TIMESTAMP_FUTURE");

        // 3. Expires at -(skew - 1s) (now - 1m59s) -> ACCEPTED (now < expires + 2m)
        byte[] expiresWithinMinusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-5))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(-2).AddSeconds(1))}</wsu:Expires>");
        using (ValidatedSoapEnvelope ok2 = await WsSecuritySoapProtector.ValidateAsync(expiresWithinMinusSkew, MakeWsSecValidationOptions(FixedNow, skew)))
        {
            ok2.Context.TimestampExpiresUtc.ShouldBe(FixedNow.AddMinutes(-2).AddSeconds(1));
        }

        // 4. Expires at -(skew + 1s) (now - 2m01s) -> REJECTED (CXML_WSSEC_TIMESTAMP_EXPIRED)
        byte[] expiresPastMinusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-5))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(-2).AddSeconds(-1))}</wsu:Expires>");
        XmlSecurityException expiredEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(expiresPastMinusSkew, MakeWsSecValidationOptions(FixedNow, skew)));
        expiredEx.FailureCode.ShouldBe("CXML_WSSEC_TIMESTAMP_EXPIRED");

        // 5. Exact boundary nowUtc == Expires with ClockSkew = Zero -> REJECTED (CXML_WSSEC_TIMESTAMP_EXPIRED)
        byte[] exactExpiry = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-5))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow)}</wsu:Expires>");
        XmlSecurityException exactEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(exactExpiry, MakeWsSecValidationOptions(FixedNow, TimeSpan.Zero)));
        exactEx.FailureCode.ShouldBe("CXML_WSSEC_TIMESTAMP_EXPIRED");
    }

    [Test]
    public async Task WsSecurityTimestamp_LifetimeOrderCardinalityAndTimezoneViolations_AllFailClosed()
    {
        WsSecuritySoapValidationOptions opts = MakeWsSecValidationOptions(FixedNow, TimeSpan.Zero);

        // 1. MaxTimestampLifetime violation (default is 10m; craft 11m lifetime)
        byte[] overLifetime = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(10))}</wsu:Expires>");
        XmlSecurityException lifeEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(overLifetime, opts));
        lifeEx.FailureCode.ShouldBe("CXML_WSSEC_INVALID_TIMESTAMP_WINDOW");

        // 2. Expires < Created
        byte[] inverted = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow)}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddSeconds(-30))}</wsu:Expires>");
        XmlSecurityException invEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(inverted, opts));
        invEx.FailureCode.ShouldBe("CXML_WSSEC_INVALID_TIMESTAMP_WINDOW");

        // 3. Missing <wsu:Created>
        byte[] missingCreated = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires>");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(missingCreated, opts))).FailureCode.ShouldBe("CXML_WSSEC_INVALID_TIMESTAMP");

        // 4. Missing <wsu:Expires>
        byte[] missingExpires = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created>");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(missingExpires, opts))).FailureCode.ShouldBe("CXML_WSSEC_INVALID_TIMESTAMP");

        // 5. Duplicate <wsu:Created>
        byte[] dupCreated = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Created>{IsoUtc(FixedNow.AddMinutes(-2))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires>");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(dupCreated, opts))).FailureCode.ShouldBe("CXML_WSSEC_INVALID_TIMESTAMP");

        // 6. Duplicate <wsu:Expires>
        byte[] dupExpires = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(4))}</wsu:Expires>");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(dupExpires, opts))).FailureCode.ShouldBe("CXML_WSSEC_INVALID_TIMESTAMP");

        // 7. Duplicate <wsu:Timestamp> inside <wsse:Security>
        byte[] validSingleTs = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires>");
        string dupTsXml = Encoding.UTF8.GetString(validSingleTs).Replace(
            "</wsse:Security>",
            $"<wsu:Timestamp wsu:Id=\"_ts_dup\"><wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires></wsu:Timestamp></wsse:Security>",
            StringComparison.Ordinal);
        XmlSecurityException dupTsEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(Encoding.UTF8.GetBytes(dupTsXml), opts));
        dupTsEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 8. Zoneless timestamp (missing 'Z' or +/-HH:MM) -> REJECTED
        byte[] zoneless = await SignCustomTimestampSoap12Async(
            _clientCertA,
            "<wsu:Created>2026-04-15T11:59:00</wsu:Created><wsu:Expires>2026-04-15T12:05:00</wsu:Expires>");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(zoneless, opts))).FailureCode.ShouldBe("CXML_WSSEC_INVALID_TIMESTAMP");

        // 9. Explicit non-Z UTC offset (+02:00) normalizes to UTC properly
        byte[] explicitOffset = await SignCustomTimestampSoap12Async(
            _clientCertA,
            "<wsu:Created>2026-04-15T13:59:00+02:00</wsu:Created><wsu:Expires>2026-04-15T14:05:00+02:00</wsu:Expires>");
        using ValidatedSoapEnvelope offsetOk = await WsSecuritySoapProtector.ValidateAsync(explicitOffset, opts);
        offsetOk.Context.TimestampCreatedUtc.ShouldBe(new DateTimeOffset(2026, 4, 15, 11, 59, 0, TimeSpan.Zero));
        offsetOk.Context.TimestampExpiresUtc.ShouldBe(new DateTimeOffset(2026, 4, 15, 12, 5, 0, TimeSpan.Zero));
    }

    [Test]
    public async Task Soap11Envelope_RejectedFailClosed_ByWsSecurityProtector_AttachmentProcessor_AndMiddleware()
    {
        byte[] soap11Bytes = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap11Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header><a:Action>{EchoAction}</a:Action><a:To>{EndpointTo}</a:To><a:MessageID>urn:uuid:s11</a:MessageID></s:Header>" +
            "<s:Body><Ping xmlns=\"urn:example:ping\">hi</Ping></s:Body></s:Envelope>");

        // 1. WsSecuritySoapProtector.ProtectAsync rejects SOAP 1.1
        XmlSecurityException protectEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ProtectAsync(soap11Bytes, new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            }));
        protectEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 2. WsSecuritySoapProtector.ValidateAsync rejects SOAP 1.1
        XmlSecurityException validateEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(soap11Bytes, MakeWsSecValidationOptions(FixedNow)));
        validateEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 3. SoapAttachmentProcessor.WriteProtectedMultipartAsync rejects SOAP 1.1
        XmlSecurityException attWriteEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
                soap11Bytes,
                [new SoapAttachmentInput { ContentId = "att1@invalid", PayloadBytes = "abc"u8.ToArray() }],
                new MemoryStream(),
                new SoapAttachmentProtectionOptions
                {
                    Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignedV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                    TimeProvider = new FixedTimeProvider(FixedNow),
                }));
        attWriteEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 4. SoapAttachmentProcessor.ValidateMultipartAsync rejects multipart carrying SOAP 1.1 root part
        const string bnd = "soap11-bnd";
        string multipartSoap11 =
            $"--{bnd}\r\nContent-ID: <root@invalid>\r\nContent-Type: application/soap+xml; charset=utf-8\r\n\r\n" +
            Encoding.UTF8.GetString(soap11Bytes) +
            $"\r\n--{bnd}\r\nContent-ID: <att1@invalid>\r\nContent-Type: application/octet-stream\r\n\r\nabc\r\n--{bnd}--\r\n";
        string multipartCt = $"multipart/related; type=\"application/soap+xml\"; start=\"<root@invalid>\"; boundary=\"{bnd}\"";

        XmlSecurityException attValEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(Encoding.UTF8.GetBytes(multipartSoap11)),
                multipartCt,
                new SoapAttachmentValidationOptions
                {
                    Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignedV1,
                    SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
                    ReplayCache = new AlwaysAcceptReplayCache(),
                    TimeProvider = new FixedTimeProvider(FixedNow),
                }));
        attValEx.FailureKind.ShouldBe(XmlSecurityFailureKind.ProfileMismatch);

        // 5. WsSecuritySoapMiddleware & SoapAttachmentMiddleware reject SOAP 1.1 over live HTTP with 0 downstream invocations
        int downstreamCalls = 0;
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using WebApplication app = builder.Build();

        app.UseCoreXmlWsSecurity(new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
            ProtectedPathPrefixes = ["/wssec"],
        });
        app.UseCoreXmlSoapAttachments(new SoapAttachmentValidationOptions
        {
            Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignedV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
            ProtectedPathPrefixes = ["/att"],
        });
        app.Run(ctx =>
        {
            Interlocked.Increment(ref downstreamCalls);
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });

        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        using (var req1 = new HttpRequestMessage(HttpMethod.Post, "/wssec") { Content = new ByteArrayContent(soap11Bytes) })
        {
            req1.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml");
            using HttpResponseMessage resp1 = await http.SendAsync(req1);
            resp1.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using (var req2 = new HttpRequestMessage(HttpMethod.Post, "/att") { Content = new StringContent(multipartSoap11, Encoding.UTF8) })
        {
            req2.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(multipartCt);
            using HttpResponseMessage resp2 = await http.SendAsync(req2);
            resp2.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        Volatile.Read(ref downstreamCalls).ShouldBe(0);
    }

    // =========================================================================
    // 2. IHE XUA SAML 2.0 Constraints, Confirmation, XSW & Attribute Projection
    // =========================================================================

    private byte[] SignSamlAssertion(string assertionXml)
    {
        var sel = XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Assertion", Saml2Ns), XmlIdAttributeRule.SamlId);
        return XmlEnvelopedSignature.Sign(
            Encoding.UTF8.GetBytes(assertionXml),
            sel,
            XmlSigningCredentials.FromCertificate(_idpCert),
            new XmlSigningOptions { Profile = XmlSignatureProfile.Saml2EnvelopedRsaSha256V1 });
    }

    private static byte[] WrapInSoap12Security(string securityInnerXml, string bodyInnerXml = "<Ping xmlns=\"urn:example:p\">ok</Ping>") =>
        Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap12Ns}\" xmlns:wsse=\"{WsseNs}\">" +
            $"<s:Header><wsse:Security s:mustUnderstand=\"1\">{securityInnerXml}</wsse:Security></s:Header>" +
            $"<s:Body>{bodyInnerXml}</s:Body></s:Envelope>");

    private XuaSamlAssertionValidator CreateXuaValidator(
        TimeSpan? clockSkew = null,
        Saml2SubjectConfirmationMethods? methods = null,
        XmlKeyInfoMatchMode matchMode = XmlKeyInfoMatchMode.PublicKey,
        HolderOfKeyProofSources proofSources = HolderOfKeyProofSources.SoapMessageSignature | HolderOfKeyProofSources.TlsClientCertificate,
        IXmlSignerTrustPolicy? svAttestingPolicy = null) =>
        new(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_idpCert], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
            ClockSkew = clockSkew ?? TimeSpan.Zero,
            AllowedSubjectConfirmationMethods = methods ?? Saml2SubjectConfirmationMethods.Bearer,
            HolderOfKeyMatchMode = matchMode,
            AllowedHolderOfKeyProofSources = proofSources,
            SenderVouchesAttestingEntityTrustPolicy = svAttestingPolicy,
        });

    private static string BuildAssertionXml(
        string id,
        string? conditionsXml,
        string? subjectXml = null,
        string? extraStatementsXml = null,
        DateTimeOffset? issueInstant = null)
    {
        string issued = IsoUtc(issueInstant ?? FixedNow.AddMinutes(-1));
        string subj = subjectXml ??
            "<saml:Subject>" +
            "<saml:NameID>dr.jane@hospital.invalid</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/>" +
            "</saml:Subject>";
        return
            $"<saml:Assertion xmlns:saml=\"{Saml2Ns}\" Version=\"2.0\" ID=\"{id}\" IssueInstant=\"{issued}\">" +
            $"<saml:Issuer>{Issuer}</saml:Issuer>" +
            subj +
            (conditionsXml ?? string.Empty) +
            (extraStatementsXml ?? string.Empty) +
            "</saml:Assertion>";
    }

    [Test]
    public void XuaSamlConditions_MissingInvertedSkewBoundariesAndAudienceRestrictions_EnforcedStrictly()
    {
        XuaSamlAssertionValidator zeroSkewValidator = CreateXuaValidator(TimeSpan.Zero);
        XuaSamlAssertionValidator twoMinSkewValidator = CreateXuaValidator(TimeSpan.FromMinutes(2));

        // 1. Missing Conditions -> rejected
        byte[] noCond = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_none", conditionsXml: null))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => zeroSkewValidator.Validate(noCond));

        // 2. Missing NotBefore -> rejected
        string noNbCond = $"<saml:Conditions NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] noNb = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_nonb", noNbCond))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => zeroSkewValidator.Validate(noNb));

        // 3. Missing NotOnOrAfter -> rejected
        string noNoaCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] noNoa = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_nonoa", noNoaCond))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => zeroSkewValidator.Validate(noNoa));

        // 4. NotBefore > NotOnOrAfter -> rejected
        string invertedCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(1))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] inverted = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_inv", invertedCond))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => twoMinSkewValidator.Validate(inverted));

        // 5. ClockSkew acceptance & boundary rejection
        //    5a. NotBefore = now + 2m (within 2m skew) -> ACCEPTED
        string nbAtSkew = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(2))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        AuthenticatedXuaContext skewOk1 = twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew1", nbAtSkew)))));
        skewOk1.AssertionId.ShouldBe("_c_skew1");

        //    5b. NotBefore = now + 2m + 1s -> REJECTED
        string nbPastSkew = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(2).AddSeconds(1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew2", nbPastSkew))))));

        //    5c. NotOnOrAfter = now - 2m + 1s (within 2m skew) -> ACCEPTED
        string noaWithinSkew = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-10))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(-2).AddSeconds(1))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        AuthenticatedXuaContext skewOk2 = twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew3", noaWithinSkew)))));
        skewOk2.AssertionId.ShouldBe("_c_skew3");

        //    5d. NotOnOrAfter = now - 2m (exact boundary: now < exp + skew is false) -> REJECTED
        string noaAtBoundary = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-10))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(-2))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew4", noaAtBoundary))))));

        // 6. AudienceRestrictions count 0 -> REJECTED
        string zeroAudRestr = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"/>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_aud0", zeroAudRestr))))));

        // 7. AudienceRestrictions count 2 -> REJECTED (CXML_XUA_INVALID_CONDITIONS)
        string twoAudRestr =
            $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            $"<saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>" +
            $"<saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>" +
            "</saml:Conditions>";
        XmlSecurityException twoAudEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_aud2", twoAudRestr))))));
        twoAudEx.FailureCode.ShouldBe("CXML_XUA_INVALID_CONDITIONS");

        // 8. Multiple <Audience> entries inside single <AudienceRestriction>: one matching -> ACCEPTED; none matching -> REJECTED
        string multiAudMatch =
            $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            $"<saml:AudienceRestriction><saml:Audience>https://other.invalid/svc</saml:Audience><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>" +
            "</saml:Conditions>";
        AuthenticatedXuaContext multiAudOk = zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_maud_ok", multiAudMatch)))));
        multiAudOk.AssertionId.ShouldBe("_c_maud_ok");

        string multiAudMiss =
            $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            "<saml:AudienceRestriction><saml:Audience>https://other1.invalid/svc</saml:Audience><saml:Audience>https://other2.invalid/svc</saml:Audience></saml:AudienceRestriction>" +
            "</saml:Conditions>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_maud_no", multiAudMiss)))))).FailureCode.ShouldBe("CXML_XUA_INVALID_AUDIENCE");
    }

    [Test]
    public void XuaSubjectConfirmation_CardinalityWindowMethod_HokModesSources_AndSenderVouchesTrustPolicy()
    {
        string validCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(10))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        XuaSamlAssertionValidator bearerValidator = CreateXuaValidator();

        // 1. Missing SubjectConfirmation -> CXML_XUA_INVALID_SUBJECT_CONFIRMATION
        byte[] noSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_0", validCond, "<saml:Subject><saml:NameID>u1</saml:NameID></saml:Subject>"))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => bearerValidator.Validate(noSc)).FailureCode.ShouldBe("CXML_XUA_INVALID_SUBJECT_CONFIRMATION");

        // 2. Multiple SubjectConfirmations -> CXML_XUA_INVALID_SUBJECT_CONFIRMATION
        byte[] twoSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_2", validCond,
                "<saml:Subject><saml:NameID>u1</saml:NameID>" +
                "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/>" +
                "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/>" +
                "</saml:Subject>"))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => bearerValidator.Validate(twoSc)).FailureCode.ShouldBe("CXML_XUA_INVALID_SUBJECT_CONFIRMATION");

        // 3. Expired SubjectConfirmationData/@NotOnOrAfter -> CXML_XUA_CONFIRMATION_EXPIRED
        byte[] expiredSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_exp", validCond,
                $"<saml:Subject><saml:NameID>u1</saml:NameID><saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"><saml:SubjectConfirmationData NotOnOrAfter=\"{IsoUtc(FixedNow)}\"/></saml:SubjectConfirmation></saml:Subject>"))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => bearerValidator.Validate(expiredSc)).FailureCode.ShouldBe("CXML_XUA_CONFIRMATION_EXPIRED");

        // 4. Future SubjectConfirmationData/@NotBefore -> CXML_XUA_CONFIRMATION_NOT_YET_VALID
        byte[] futureSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_fut", validCond,
                $"<saml:Subject><saml:NameID>u1</saml:NameID><saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"><saml:SubjectConfirmationData NotBefore=\"{IsoUtc(FixedNow.AddSeconds(10))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"/></saml:SubjectConfirmation></saml:Subject>"))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => bearerValidator.Validate(futureSc)).FailureCode.ShouldBe("CXML_XUA_CONFIRMATION_NOT_YET_VALID");

        // 5. Wrong confirmation Method URI -> rejected
        byte[] wrongMethod = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_badm", validCond,
                "<saml:Subject><saml:NameID>u1</saml:NameID><saml:SubjectConfirmation Method=\"urn:example:unknown-method\"/></saml:Subject>"))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => bearerValidator.Validate(wrongMethod)).FailureCode.ShouldBe("CXML_XUA_NON_BEARER_CONFIRMATION");

        // 6. HolderOfKeyMatchMode: PublicKey vs CertificateThumbprint using two distinct certs with the SAME RSA public key!
        Assert.That(
            _clientCertBSameKey.GetCertHashString(HashAlgorithmName.SHA256),
            Is.Not.EqualTo(_clientCertA.GetCertHashString(HashAlgorithmName.SHA256)));
        string hokSubject =
            "<saml:Subject><saml:NameID>hok-user</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:holder-of-key\">" +
            $"<saml:SubjectConfirmationData NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:X509Data>" +
            $"<ds:X509Certificate>{Convert.ToBase64String(_clientCertA.RawData)}</ds:X509Certificate>" +
            "</ds:X509Data></ds:KeyInfo></saml:SubjectConfirmationData></saml:SubjectConfirmation></saml:Subject>";
        byte[] hokEnvelope = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_sc_hok", validCond, hokSubject))));

        XuaSamlAssertionValidator hokPubKeyVal = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.HolderOfKey,
            matchMode: XmlKeyInfoMatchMode.PublicKey);
        XuaSamlAssertionValidator hokThumbVal = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.HolderOfKey,
            matchMode: XmlKeyInfoMatchMode.CertificateThumbprint);

        // Same-key rotated cert (_clientCertBSameKey): PublicKey accepts, CertificateThumbprint rejects!
        AuthenticatedXuaContext pubOk = hokPubKeyVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertBSameKey });
        pubOk.ConfirmationMethod.ShouldBe(Saml2SubjectConfirmationMethods.HolderOfKey);

        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => hokThumbVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertBSameKey })).FailureCode.ShouldBe("CXML_XUA_HOK_PROOF_MISMATCH");

        // Exact cert (_clientCertA): CertificateThumbprint accepts!
        AuthenticatedXuaContext thumbOk = hokThumbVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertA });
        thumbOk.AssertionId.ShouldBe("_sc_hok");

        // 7. AllowedHolderOfKeyProofSources filtering
        XuaSamlAssertionValidator tlsOnlyVal = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.HolderOfKey,
            proofSources: HolderOfKeyProofSources.TlsClientCertificate);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => tlsOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { SoapMessageSignerCertificate = _clientCertA })).FailureCode.ShouldBe("CXML_XUA_HOK_MISSING_PROOF");
        tlsOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertA }).AssertionId.ShouldBe("_sc_hok");

        XuaSamlAssertionValidator soapSigOnlyVal = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.HolderOfKey,
            proofSources: HolderOfKeyProofSources.SoapMessageSignature);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => soapSigOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertA })).FailureCode.ShouldBe("CXML_XUA_HOK_MISSING_PROOF");
        soapSigOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { SoapMessageSignerCertificate = _clientCertA }).AssertionId.ShouldBe("_sc_hok");

        // 8. SenderVouchesAttestingEntityTrustPolicy
        string svAssertion = BuildAssertionXml(
            "_sc_sv1",
            validCond,
            "<saml:Subject><saml:NameID>sv-user</saml:NameID><saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:sender-vouches\"/></saml:Subject>");
        byte[] svEnvelope = WrapInSoap12Security(svAssertion);

        XuaSamlAssertionValidator svTrustValidator = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.SenderVouches,
            svAttestingPolicy: new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)));

        // Trusted attesting entity -> ACCEPTED
        AuthenticatedXuaContext svOk = svTrustValidator.Validate(svEnvelope, new XuaProofOfPossession
        {
            SoapMessageSignerCertificate = _clientCertA,
            SignedAssertionIds = ["_sc_sv1"],
        });
        svOk.ConfirmationMethod.ShouldBe(Saml2SubjectConfirmationMethods.SenderVouches);

        // Untrusted attesting entity -> REJECTED (CXML_XUA_SV_UNTRUSTED_ATTESTING_ENTITY)
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => svTrustValidator.Validate(svEnvelope, new XuaProofOfPossession
            {
                SoapMessageSignerCertificate = _otherCert,
                SignedAssertionIds = ["_sc_sv1"],
            })).FailureCode.ShouldBe("CXML_XUA_SV_UNTRUSTED_ATTESTING_ENTITY");

        // Missing SoapMessageSignerCertificate when attesting trust policy is configured -> REJECTED (CXML_XUA_SV_ATTESTING_CERT_REQUIRED)
        var signerOnlySummary = new XmlVerifiedSigner(
            _clientCertA.Subject,
            _clientCertA.GetCertHashString(HashAlgorithmName.SHA256),
            FixedNow.AddDays(-1),
            FixedNow.AddDays(10));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => svTrustValidator.Validate(svEnvelope, new XuaProofOfPossession
            {
                SoapMessageSigner = signerOnlySummary,
                SignedAssertionIds = ["_sc_sv1"],
            })).FailureCode.ShouldBe("CXML_XUA_SV_ATTESTING_CERT_REQUIRED");
    }

    [Test]
    public void XuaSamlXswAttacks_ExtensionsAdviceDsObjectWrapperAndDuplicateAssertion_AllFailClosed()
    {
        string validCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(10))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        string signedAssertion = Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_xsw_orig", validCond)));
        string evilUnsignedAssertion = BuildAssertionXml(
            "_xsw_evil",
            validCond,
            "<saml:Subject><saml:NameID>admin-attacker</saml:NameID><saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/></saml:Subject>");

        XuaSamlAssertionValidator validator = CreateXuaValidator();

        // 1. Clone-and-wrap signed assertion inside <Extensions> inside <wsse:Security> + evil assertion directly in <wsse:Security>
        byte[] wrapExtensions = WrapInSoap12Security($"<Extensions xmlns=\"urn:example:ext\">{signedAssertion}</Extensions>{evilUnsignedAssertion}");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(wrapExtensions));

        // 2. Clone-and-wrap signed assertion inside <Wrapper> inside <wsse:Security> (alone, no direct assertion)
        byte[] wrapOnly = WrapInSoap12Security($"<Wrapper xmlns=\"urn:example:w\">{signedAssertion}</Wrapper>");
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(wrapOnly));

        // 3. Clone-and-wrap signed assertion inside <saml:Advice> of an outer unsigned evil assertion!
        string evilWithAdvice = evilUnsignedAssertion.Replace(
            "</saml:Assertion>",
            $"<saml:Advice>{signedAssertion}</saml:Advice></saml:Assertion>",
            StringComparison.Ordinal);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapInSoap12Security(evilWithAdvice)));

        // 4. Clone-and-wrap signed assertion inside <ds:Object> inside a forged outer signature
        var doc = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        doc.LoadXml(signedAssertion);
        XmlElement sigElem = (XmlElement)doc.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!;
        XmlElement clonedWithoutSig = (XmlElement)doc.DocumentElement!.CloneNode(deep: true);
        clonedWithoutSig.RemoveChild(clonedWithoutSig.GetElementsByTagName("Signature", "http://www.w3.org/2000/09/xmldsig#")[0]!);
        doc.GetElementsByTagName("NameID", Saml2Ns)[0]!.InnerText = "attacker@evil.invalid";
        XmlElement dsObj = doc.CreateElement("Object", "http://www.w3.org/2000/09/xmldsig#");
        dsObj.AppendChild(clonedWithoutSig);
        sigElem.AppendChild(dsObj);
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapInSoap12Security(doc.OuterXml)));

        // 5. Duplicate <saml:Assertion> inside <wsse:Security>
        string secondSigned = Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_xsw_second", validCond)));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(WrapInSoap12Security(signedAssertion + secondSigned)));

        // 6. Duplicate ID attribute elsewhere in envelope
        byte[] dupIdBody = WrapInSoap12Security(signedAssertion, "<Decoy xmlns=\"urn:example:p\" ID=\"_xsw_orig\"/>");
        XmlSecurityException dupIdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(dupIdBody));
        dupIdEx.FailureKind.ShouldBe(XmlSecurityFailureKind.AmbiguousTarget);
    }

    [Test]
    public void XuaAttributesProjectionAndAuthnStatement_ProjectedAccuratelyIntoClaimsPrincipal()
    {
        string validCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(10))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        string authnInstant = IsoUtc(FixedNow.AddMinutes(-2));

        string statements =
            $"<saml:AuthnStatement AuthnInstant=\"{authnInstant}\">" +
            "<saml:AuthnContext><saml:AuthnContextClassRef>urn:oasis:names:tc:SAML:2.0:ac:classes:TLSClient</saml:AuthnContextClassRef></saml:AuthnContext>" +
            "</saml:AuthnStatement>" +
            "<saml:AttributeStatement>" +
            "<saml:Attribute Name=\"urn:oasis:names:tc:xspa:1.0:subject:subject-id\"><saml:AttributeValue>Dr. Ada Lovelace</saml:AttributeValue></saml:Attribute>" +
            "<saml:Attribute Name=\"urn:oasis:names:tc:xspa:1.0:subject:purposeofuse\"><saml:AttributeValue><PurposeOfUse xmlns=\"urn:hl7-org:v3\" code=\"TREATMENT\" codeSystem=\"2.16.840.1.113883.3.18.7.1\"/></saml:AttributeValue></saml:Attribute>" +
            "<saml:Attribute Name=\"urn:oasis:names:tc:xacml:2.0:role\"><saml:AttributeValue><Role xmlns=\"urn:hl7-org:v3\" code=\"112247003\" codeSystem=\"2.16.840.1.113883.6.96\"/></saml:AttributeValue></saml:Attribute>" +
            "<saml:Attribute Name=\"urn:ihe:iti:xca:2010:homeCommunityId\"><saml:AttributeValue>urn:oid:2.16.840.1.113883.3.72.5.9.1</saml:AttributeValue></saml:Attribute>" +
            "</saml:AttributeStatement>";

        byte[] signed = SignSamlAssertion(BuildAssertionXml("_xua_attrs_1", validCond, extraStatementsXml: statements));
        AuthenticatedXuaContext ctx = CreateXuaValidator().Validate(WrapInSoap12Security(Encoding.UTF8.GetString(signed)));

        ClaimsPrincipal principal = ctx.Principal;
        (principal.Identity?.IsAuthenticated).ShouldBe(true);
        principal.FindFirstValue(ClaimTypes.NameIdentifier).ShouldBe("dr.jane@hospital.invalid");
        principal.FindFirstValue("urn:oasis:names:tc:xspa:1.0:subject:subject-id").ShouldBe("Dr. Ada Lovelace");
        (principal.FindFirstValue("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse") ?? string.Empty).ShouldContain("TREATMENT",Case.Sensitive);
        (principal.FindFirstValue("urn:oasis:names:tc:xacml:2.0:role") ?? string.Empty).ShouldContain("112247003",Case.Sensitive);
        principal.FindFirstValue("urn:ihe:iti:xca:2010:homeCommunityId").ShouldBe("urn:oid:2.16.840.1.113883.3.72.5.9.1");
        principal.FindFirstValue(ClaimTypes.AuthenticationMethod).ShouldBe("urn:oasis:names:tc:SAML:2.0:ac:classes:TLSClient");
        string.IsNullOrEmpty(principal.FindFirstValue(ClaimTypes.AuthenticationInstant)).ShouldBeFalse();
    }

    // =========================================================================
    // 3. SwA / MTOM Malformed Transfer Encodings
    // =========================================================================

    [Test]
    public async Task SwaAndMtom_MalformedBase64AndUnsupportedTransferEncodings_FailClosed()
    {
        byte[] soap12 = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap12Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header><a:Action s:mustUnderstand=\"1\">{EchoAction}</a:Action><a:To s:mustUnderstand=\"1\">{EndpointTo}</a:To><a:MessageID>urn:uuid:te-1</a:MessageID></s:Header>" +
            "<s:Body><Doc xmlns=\"urn:example:doc\"><xop:Include xmlns:xop=\"http://www.w3.org/2004/08/xop/include\" href=\"cid:att-1@invalid\"/></Doc></s:Body></s:Envelope>");

        // Build a legitimately signed Base64-encoded SwA multipart package, then corrupt the Base64 attachment body
        using var validMs = new MemoryStream();
        string ct = await SoapAttachmentProcessor.WriteProtectedMultipartAsync(
            soap12,
            [new SoapAttachmentInput { ContentId = "att-1@invalid", TransferEncoding = SoapAttachmentTransferEncoding.Base64, PayloadBytes = "hello-attachment"u8.ToArray() }],
            validMs,
            new SoapAttachmentProtectionOptions
            {
                Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignedV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        string validWire = Encoding.UTF8.GetString(validMs.ToArray());
        string b64Payload = Convert.ToBase64String("hello-attachment"u8.ToArray());
        validWire.ShouldContain(b64Payload,Case.Sensitive);

        SoapAttachmentValidationOptions valOpts = new()
        {
            Profile = SoapAttachmentSecurityProfile.SwaContentOnlySignedV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
        };

        // 1. Invalid Base64 padding (e.g. "ABC=" / non-canonical length)
        foreach (string badB64 in new[] { "ABC=", "=====", "aGVsbG8!@#$", "A" })
        {
            string corrupted = validWire.Replace(b64Payload, badB64, StringComparison.Ordinal);
            XmlSecurityException ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(
                    new MemoryStream(Encoding.UTF8.GetBytes(corrupted)),
                    ct,
                    valOpts));
            ex.FailureCode.ShouldBe("CXML_ATT_INVALID_BASE64");
        }

        // 2. Unsupported Content-Transfer-Encoding (quoted-printable) -> CXML_ATT_UNSUPPORTED_TRANSFER_ENCODING
        string qpWire = validWire.Replace("Content-Transfer-Encoding: base64", "Content-Transfer-Encoding: quoted-printable", StringComparison.OrdinalIgnoreCase);
        Assert.That(qpWire, Is.Not.EqualTo(validWire));
        XmlSecurityException qpEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(Encoding.UTF8.GetBytes(qpWire)),
                ct,
                valOpts));
        qpEx.FailureCode.ShouldBe("CXML_ATT_UNSUPPORTED_TRANSFER_ENCODING");
    }

    // =========================================================================
    // 4. Combined WS-Security + XUA Assertion Binding & Replay Ordering Hardening
    // =========================================================================

    private static byte[] BuildUnsignedSoap12WithWsa(string securityInnerXml = "", string? messageId = null)
    {
        string mid = messageId ?? "urn:uuid:" + Guid.NewGuid().ToString("D");
        return Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap12Ns}\" xmlns:a=\"{WsaNs}\" xmlns:wsse=\"{WsseNs}\">" +
            $"<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{EchoAction}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{EndpointTo}</a:To>" +
            $"<a:MessageID>{mid}</a:MessageID>" +
            $"<wsse:Security s:mustUnderstand=\"1\">{securityInnerXml}</wsse:Security>" +
            $"</s:Header>" +
            "<s:Body><Ping xmlns=\"urn:example:ping\">ok</Ping></s:Body>" +
            "</s:Envelope>");
    }

    private string BuildSignedBearerAssertionXml(string id, string subjectNameId)
    {
        string validCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(10))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        string subjectXml =
            $"<saml:Subject><saml:NameID>{subjectNameId}</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/></saml:Subject>";
        return Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml(id, validCond, subjectXml)));
    }

    private string BuildSignedHokAssertionXml(string id, string subjectNameId, X509Certificate2 holderCert)
    {
        string validCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(10))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        string subjectXml =
            $"<saml:Subject><saml:NameID>{subjectNameId}</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:holder-of-key\">" +
            $"<saml:SubjectConfirmationData NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            "<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:X509Data>" +
            $"<ds:X509Certificate>{Convert.ToBase64String(holderCert.RawData)}</ds:X509Certificate>" +
            "</ds:X509Data></ds:KeyInfo></saml:SubjectConfirmationData></saml:SubjectConfirmation></saml:Subject>";
        return Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml(id, validCond, subjectXml)));
    }
    [TestCase(Saml2SubjectConfirmationMethods.Bearer)]
    [TestCase(Saml2SubjectConfirmationMethods.HolderOfKey)]
    public async Task CombinedWsSecurityAndXua_SignSamlAssertionWhenPresent_RoundTripsAndSeparatesSoapVsIdpSigners(
        Saml2SubjectConfirmationMethods confirmationMethod)
    {
        WsSecuritySoapProfile profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signSamlAssertionWhenPresent: true);

        string assertionId = confirmationMethod == Saml2SubjectConfirmationMethods.Bearer ? "_comb_bearer_1" : "_comb_hok_1";
        string assertionXml = confirmationMethod == Saml2SubjectConfirmationMethods.Bearer
            ? BuildSignedBearerAssertionXml(assertionId, "dr.alice@hospital.invalid")
            : BuildSignedHokAssertionXml(assertionId, "dr.alice@hospital.invalid", _clientCertA);

        byte[] protectedEnvelope = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(assertionXml),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        var recordingSoapPolicy = new RecordingSignerTrustPolicy([_clientCertA], FixedNow);
        XuaSamlAssertionValidator xuaValidator = CreateXuaValidator(methods: confirmationMethod);

        using ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(
            protectedEnvelope,
            new WsSecuritySoapValidationOptions
            {
                Profile = profile,
                SignerTrustPolicy = recordingSoapPolicy,
                ReplayCache = new AlwaysAcceptReplayCache(),
                TimeProvider = new FixedTimeProvider(FixedNow),
                XuaValidator = xuaValidator,
                RequireXuaAssertion = true,
            });

        // Verify UntrustedSignerHint and SOAP signer identity came from the SOAP signature (_clientCertA), NOT the preceding IdP assertion signature (_idpCert).
        recordingSoapPolicy.Hints.ShouldNotBeEmpty();
        CryptographicOperations.FixedTimeEquals(recordingSoapPolicy.Hints[0].RawCertificateDer.Span, _clientCertA.RawData).ShouldBeTrue();
        recordingSoapPolicy.Hints.ShouldAllMatch(hint =>
            CryptographicOperations.FixedTimeEquals(hint.RawCertificateDer.Span, _idpCert.RawData).ShouldBeFalse());

        validated.Context.Signer.ThumbprintSha256.ShouldBe(_clientCertA.GetCertHashString(HashAlgorithmName.SHA256));
        validated.Context.XuaContext.ShouldNotBeNull();
        validated.Context.XuaContext!.AssertionId.ShouldBe(assertionId);
        validated.Context.XuaContext.ConfirmationMethod.ShouldBe(confirmationMethod);
        validated.Context.XuaContext.Signer.ThumbprintSha256.ShouldBe(_idpCert.GetCertHashString(HashAlgorithmName.SHA256));
        validated.Context.Principal.FindFirstValue(ClaimTypes.NameIdentifier).ShouldBe("dr.alice@hospital.invalid");
    }
    [TestCase(Saml2SubjectConfirmationMethods.Bearer)]
    [TestCase(Saml2SubjectConfirmationMethods.HolderOfKey)]
    public async Task CombinedWsSecurityAndXua_PrincipalSwapAttack_RejectedFailClosed(
        Saml2SubjectConfirmationMethods confirmationMethod)
    {
        WsSecuritySoapProfile profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signSamlAssertionWhenPresent: true);

        string assertionA = confirmationMethod == Saml2SubjectConfirmationMethods.Bearer
            ? BuildSignedBearerAssertionXml("_swap_user_a", "dr.alice@hospital.invalid")
            : BuildSignedHokAssertionXml("_swap_user_a", "dr.alice@hospital.invalid", _clientCertA);

        // Second valid IdP-signed assertion (User B), even bound to the exact same shared gateway cert (_clientCertA) in HoK mode!
        string assertionB = confirmationMethod == Saml2SubjectConfirmationMethods.Bearer
            ? BuildSignedBearerAssertionXml("_swap_user_b", "dr.mallory@hospital.invalid")
            : BuildSignedHokAssertionXml("_swap_user_b", "dr.mallory@hospital.invalid", _clientCertA);

        // Same-ID swap (validly IdP-signed assertion with identical ID "_swap_user_a" but different principal)
        string assertionBSameId = confirmationMethod == Saml2SubjectConfirmationMethods.Bearer
            ? BuildSignedBearerAssertionXml("_swap_user_a", "dr.mallory@hospital.invalid")
            : BuildSignedHokAssertionXml("_swap_user_a", "dr.mallory@hospital.invalid", _clientCertA);

        byte[] signedA = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(assertionA),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        string signedAXml = Encoding.UTF8.GetString(signedA);
        signedAXml.ShouldContain(assertionA,Case.Sensitive);

        WsSecuritySoapValidationOptions MakeValidationOptions() => new()
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
            XuaValidator = CreateXuaValidator(methods: confirmationMethod),
            RequireXuaAssertion = true,
        };

        // 1. Different-ID swap -> rejected with CXML_SEC_UNEXPECTED_REFERENCE_URI
        byte[] swappedDiffId = Encoding.UTF8.GetBytes(signedAXml.Replace(assertionA, assertionB, StringComparison.Ordinal));
        XmlSecurityException diffIdEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(swappedDiffId, MakeValidationOptions()));
        diffIdEx.FailureCode.ShouldBe("CXML_SEC_UNEXPECTED_REFERENCE_URI");

        // 2. Same-ID swap -> rejected with CXML_SEC_REFERENCE_DIGEST_MISMATCH
        byte[] swappedSameId = Encoding.UTF8.GetBytes(signedAXml.Replace(assertionA, assertionBSameId, StringComparison.Ordinal));
        XmlSecurityException sameIdEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(swappedSameId, MakeValidationOptions()));
        sameIdEx.FailureCode.ShouldBe("CXML_SEC_REFERENCE_DIGEST_MISMATCH");
    }

    [Test]
    public async Task CombinedWsSecurityAndXua_OptionalAssertionWithSignSamlAssertionWhenPresent_RejectsStrippingAndInjection()
    {
        WsSecuritySoapProfile profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            .WithExtendedHeaderProtection(signSamlAssertionWhenPresent: true);

        string bearerAssertion = BuildSignedBearerAssertionXml("_opt_bearer_1", "dr.alice@hospital.invalid");

        WsSecuritySoapValidationOptions MakeOptions() => new()
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
            XuaValidator = CreateXuaValidator(methods: Saml2SubjectConfirmationMethods.Bearer),
            RequireXuaAssertion = false,
        };

        // 1. Strip <saml:Assertion> from a request that originally signed it -> rejected (CXML_SEC_REFERENCE_COUNT_MISMATCH)
        byte[] signedWithAssertion = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(bearerAssertion),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });
        string withAssertionXml = Encoding.UTF8.GetString(signedWithAssertion);
        byte[] strippedEnvelope = Encoding.UTF8.GetBytes(withAssertionXml.Replace(bearerAssertion, string.Empty, StringComparison.Ordinal));

        XmlSecurityException stripEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(strippedEnvelope, MakeOptions()));
        stripEx.FailureCode.ShouldBe("CXML_SEC_REFERENCE_COUNT_MISMATCH");

        // 2. Inject stolen Bearer assertion into an assertionless signed request -> rejected (CXML_SEC_REFERENCE_COUNT_MISMATCH)
        byte[] signedWithoutAssertion = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(securityInnerXml: string.Empty),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });
        string withoutAssertionXml = Encoding.UTF8.GetString(signedWithoutAssertion);
        byte[] injectedEnvelope = Encoding.UTF8.GetBytes(withoutAssertionXml.Replace("</wsse:Security>", bearerAssertion + "</wsse:Security>", StringComparison.Ordinal));

        XmlSecurityException injectEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(injectedEnvelope, MakeOptions()));
        injectEx.FailureCode.ShouldBe("CXML_SEC_REFERENCE_COUNT_MISMATCH");
    }

    [Test]
    public async Task CombinedWsSecurityAndXua_PreEmptiveAssertionBurnAttack_FailsWsSecReplayBeforeTouchingXuaReplayCache()
    {
        var soapReplayCache = new BoundedMemoryReplayCache();
        var xuaReplayCache = new BoundedMemoryReplayCache();

        var xuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_idpCert], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = xuaReplayCache,
            TimeProvider = new FixedTimeProvider(FixedNow),
            AllowedSubjectConfirmationMethods = Saml2SubjectConfirmationMethods.Bearer,
        });

        // Default profile where assertion is not covered by the SOAP signature, allowing an attacker
        // to splice a victim's fresh assertion into an already-replayed SOAP envelope without invalidating SOAP XMLDSig.
        WsSecuritySoapProfile profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1;

        WsSecuritySoapValidationOptions MakeValidationOptions() => new()
        {
            Profile = profile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ReplayCache = soapReplayCache,
            TimeProvider = new FixedTimeProvider(FixedNow),
            XuaValidator = xuaValidator,
            RequireXuaAssertion = true,
        };

        string attackerAssertion = BuildSignedBearerAssertionXml("_burn_initial", "dr.attacker@hospital.invalid");
        string victimFreshAssertion = BuildSignedBearerAssertionXml("_burn_victim_fresh", "dr.victim@hospital.invalid");

        // Step 1: Legitimate request #1 establishes the replayed WS-Security envelope in soapReplayCache.
        byte[] replayedEnvelope = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(attackerAssertion, messageId: "urn:uuid:burn-msg-1"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        using (ValidatedSoapEnvelope initialOk = await WsSecuritySoapProtector.ValidateAsync(replayedEnvelope, MakeValidationOptions()))
        {
            initialOk.Context.XuaContext!.AssertionId.ShouldBe("_burn_initial");
        }
        xuaReplayCache.Count.ShouldBe(1);

        // Step 2: Attacker splices victim's fresh assertion into the already-replayed SOAP envelope.
        // Must fail at Stage 5 (CXML_WSSEC_REPLAY_DETECTED) and MUST NOT record "_burn_victim_fresh" in xuaReplayCache!
        byte[] splicedReplay = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(replayedEnvelope).Replace(attackerAssertion, victimFreshAssertion, StringComparison.Ordinal));

        XmlSecurityException replayEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(splicedReplay, MakeValidationOptions()));
        replayEx.FailureCode.ShouldBe("CXML_WSSEC_REPLAY_DETECTED");
        xuaReplayCache.Count.ShouldBe(1);

        // Step 3: Victim sends their fresh assertion in a legitimate non-replayed WS-Security envelope -> MUST SUCCEED!
        byte[] victimLegitEnvelope = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(victimFreshAssertion, messageId: "urn:uuid:burn-msg-2"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        using (ValidatedSoapEnvelope victimOk = await WsSecuritySoapProtector.ValidateAsync(victimLegitEnvelope, MakeValidationOptions()))
        {
            victimOk.Context.XuaContext!.AssertionId.ShouldBe("_burn_victim_fresh");
            victimOk.Context.Principal.FindFirstValue(ClaimTypes.NameIdentifier).ShouldBe("dr.victim@hospital.invalid");
        }
        xuaReplayCache.Count.ShouldBe(2);

        // Step 4: Reusing victim's assertion in a third distinct SOAP envelope now fails with XUA replay detection.
        byte[] victimReplayEnvelope = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(victimFreshAssertion, messageId: "urn:uuid:burn-msg-3"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        XmlSecurityException xuaReplayEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(victimReplayEnvelope, MakeValidationOptions()));
        xuaReplayEx.FailureCode.ShouldBe("CXML_XUA_REPLAY_DETECTED");
    }

    [Test]
    public void P30_M07_MaxAssertionLifetime_ExpiredTlsCertHoK_AndMinHeapReplayCache()
    {
        // 1. Constructor bounds on MaxAssertionLifetime
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            TimeProvider = new FixedTimeProvider(FixedNow),
            MaxAssertionLifetime = TimeSpan.Zero,
        }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            TimeProvider = new FixedTimeProvider(FixedNow),
            MaxAssertionLifetime = TimeSpan.FromHours(25),
        }));

        // 2. Over-long assertion lifetime (> default 1h, and > custom 10m) rejected with CXML_XUA_INVALID_LIFETIME
        XuaSamlAssertionValidator defaultValidator = CreateXuaValidator();
        string twoHourCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddHours(2))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] twoHourSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_m07_2h", twoHourCond))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => defaultValidator.Validate(twoHourSoap)).FailureCode.ShouldBe("CXML_XUA_INVALID_LIFETIME");

        XuaSamlAssertionValidator tenMinValidator = new(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_idpCert], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
            MaxAssertionLifetime = TimeSpan.FromMinutes(10),
        });
        string fifteenMinCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(10))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] fifteenMinSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_m07_15m", fifteenMinCond))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => tenMinValidator.Validate(fifteenMinSoap)).FailureCode.ShouldBe("CXML_XUA_INVALID_LIFETIME");

        // 3. Expired and not-yet-valid TLS client certificates rejected in HoK
        using var expiredRsa = RSA.Create(2048);
        var expiredReq = new CertificateRequest("CN=expired-tls.invalid", expiredRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 expiredEphemeral = expiredReq.CreateSelfSigned(FixedNow.AddDays(-10), FixedNow.AddMinutes(-5));
        using X509Certificate2 expiredTlsCert = X509CertificateLoader.LoadPkcs12(expiredEphemeral.Export(X509ContentType.Pfx), password: null);

        using var futureRsa = RSA.Create(2048);
        var futureReq = new CertificateRequest("CN=future-tls.invalid", futureRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 futureEphemeral = futureReq.CreateSelfSigned(FixedNow.AddMinutes(5), FixedNow.AddDays(10));
        using X509Certificate2 futureTlsCert = X509CertificateLoader.LoadPkcs12(futureEphemeral.Export(X509ContentType.Pfx), password: null);

        XuaSamlAssertionValidator hokTlsValidator = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.HolderOfKey,
            proofSources: HolderOfKeyProofSources.TlsClientCertificate);
        string validCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";

        string expiredSubj =
            "<saml:Subject><saml:NameID>tls-user</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:holder-of-key\">" +
            $"<saml:SubjectConfirmationData NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:X509Data><ds:X509Certificate>{Convert.ToBase64String(expiredTlsCert.RawData)}</ds:X509Certificate></ds:X509Data></ds:KeyInfo>" +
            "</saml:SubjectConfirmationData></saml:SubjectConfirmation></saml:Subject>";
        byte[] expiredHokSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_m07_exp_tls", validCond, expiredSubj))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            hokTlsValidator.Validate(expiredHokSoap, new XuaProofOfPossession { TlsClientCertificate = expiredTlsCert })).FailureCode.ShouldBe("CXML_XUA_HOK_PROOF_MISMATCH");

        string futureSubj =
            "<saml:Subject><saml:NameID>tls-user</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:holder-of-key\">" +
            $"<saml:SubjectConfirmationData NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:X509Data><ds:X509Certificate>{Convert.ToBase64String(futureTlsCert.RawData)}</ds:X509Certificate></ds:X509Data></ds:KeyInfo>" +
            "</saml:SubjectConfirmationData></saml:SubjectConfirmation></saml:Subject>";
        byte[] futureHokSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_m07_fut_tls", validCond, futureSubj))));
        ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() =>
            hokTlsValidator.Validate(futureHokSoap, new XuaProofOfPossession { TlsClientCertificate = futureTlsCert })).FailureCode.ShouldBe("CXML_XUA_HOK_PROOF_MISMATCH");

        // 4. BoundedMemoryReplayCache min-heap: fast O(1) rejection when full, selective eviction on expiry, safe re-insertion.
        var cache = new BoundedMemoryReplayCache(maxEntries: 4);
        cache.CheckAndRecord("k1", FixedNow.AddSeconds(10), FixedNow).ShouldBe(XmlReplayCheckResult.Accepted);
        cache.CheckAndRecord("k2", FixedNow.AddSeconds(30), FixedNow).ShouldBe(XmlReplayCheckResult.Accepted);
        cache.CheckAndRecord("k3", FixedNow.AddSeconds(60), FixedNow).ShouldBe(XmlReplayCheckResult.Accepted);
        cache.CheckAndRecord("k4", FixedNow.AddSeconds(90), FixedNow).ShouldBe(XmlReplayCheckResult.Accepted);
        cache.CheckAndRecord("k5", FixedNow.AddSeconds(120), FixedNow).ShouldBe(XmlReplayCheckResult.Unavailable);
        cache.CheckAndRecord("k1", FixedNow.AddSeconds(120), FixedNow).ShouldBe(XmlReplayCheckResult.Replayed);

        // Re-insert k1 after it expires, verify stale heap entry for k1's old expiry does not evict new k1!
        DateTimeOffset t15 = FixedNow.AddSeconds(15);
        cache.CheckAndRecord("k1", FixedNow.AddSeconds(120), t15).ShouldBe(XmlReplayCheckResult.Accepted);
        // Now advance past k2 (30s): k2 evicts, k1 (120s) stays live!
        DateTimeOffset t35 = FixedNow.AddSeconds(35);
        cache.CheckAndRecord("k5", FixedNow.AddSeconds(120), t35).ShouldBe(XmlReplayCheckResult.Accepted);
        cache.CheckAndRecord("k1", FixedNow.AddSeconds(180), t35).ShouldBe(XmlReplayCheckResult.Replayed);
        // k1, k3, k4, k5 remain live so cache is full again (4/4).
        cache.CheckAndRecord("k2", FixedNow.AddSeconds(180), t35).ShouldBe(XmlReplayCheckResult.Unavailable);
    }

    [Test]
    public async Task L01_WsSecuritySignThenEncrypt_AllowsSignatureKeyInfoSecurityTokenReference()
    {
        byte[] plainSoap12 = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap12Ns}\" xmlns:a=\"{WsaNs}\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{EchoAction}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{EndpointTo}</a:To>" +
            "<a:MessageID>urn:uuid:aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee</a:MessageID>" +
            "</s:Header>" +
            "<s:Body><Echo>hello-ste</Echo></s:Body>" +
            "</s:Envelope>");

        byte[] protectedBytes = await WsSecuritySoapProtector.ProtectAsync(plainSoap12, new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(_idpCert, "server-enc"),
            TimeProvider = new FixedTimeProvider(FixedNow),
        });

        // Inject <wsse:SecurityTokenReference/> into the unsigned <Signature>/<KeyInfo> block
        // (BuildStandaloneSignatureUtf8 emits unprefixed XMLDSig elements).
        string xml = Encoding.UTF8.GetString(protectedBytes);
        int sigIdx = xml.IndexOf("<Signature", StringComparison.Ordinal);
        string kiOpen = "<KeyInfo";
        string kiCloseTag = "</KeyInfo>";
        if (sigIdx < 0)
        {
            sigIdx = xml.IndexOf("<ds:Signature", StringComparison.Ordinal);
            kiOpen = "<ds:KeyInfo";
            kiCloseTag = "</ds:KeyInfo>";
        }
        int kiIdx = sigIdx >= 0 ? xml.IndexOf(kiOpen, sigIdx, StringComparison.Ordinal) : -1;
        int kiClose = kiIdx >= 0 ? xml.IndexOf(kiCloseTag, kiIdx, StringComparison.Ordinal) : -1;
        (sigIdx >= 0 && kiIdx > sigIdx && kiClose > kiIdx).ShouldBeTrue();
        string mutated = xml[..kiClose] + "<wsse:SecurityTokenReference/>" + xml[kiClose..];

        using ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(
            Encoding.UTF8.GetBytes(mutated),
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], timeProvider: new FixedTimeProvider(FixedNow)),
                DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromRsa(_idpRsa, "server-enc", _idpCert),
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = new FixedTimeProvider(FixedNow),
            },
            httpContentTypeAction: EchoAction);

        validated.Context.SoapBodyIsProtected.ShouldBeTrue();
        validated.Context.WasEncrypted.ShouldBeTrue();
        Encoding.UTF8.GetString(validated.VerifiedBodyUtf8.Span).ShouldContain("hello-ste",Case.Sensitive);
    }
    [TestCase(XuaVerificationMode.SingleVerify)]
    [TestCase(XuaVerificationMode.DualVerify)]
    public void Issue1260_XuaCommentOrProcessingInstructionInsideNameIdIssuerOrAudience_RejectedFailClosed(
        XuaVerificationMode verificationMode)
    {
        var validator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_idpCert], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = new FixedTimeProvider(FixedNow),
            VerificationMode = verificationMode,
        });

        string nb = IsoUtc(FixedNow.AddMinutes(-5));
        string noa = IsoUtc(FixedNow.AddMinutes(10));
        string issued = IsoUtc(FixedNow.AddMinutes(-1));

        foreach (string injection in new[] { "<!--evil-->", "<?pi evil?>" })
        {
            // 1. Inside <saml:NameID>
            string nameIdAssertion =
                $"<saml:Assertion xmlns:saml=\"{Saml2Ns}\" Version=\"2.0\" ID=\"_inj_nid\" IssueInstant=\"{issued}\">" +
                $"<saml:Issuer>{Issuer}</saml:Issuer>" +
                $"<saml:Subject><saml:NameID>dr.jane{injection}@hospital.invalid</saml:NameID>" +
                "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/></saml:Subject>" +
                $"<saml:Conditions NotBefore=\"{nb}\" NotOnOrAfter=\"{noa}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>" +
                "</saml:Assertion>";
            byte[] signedNameIdSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(nameIdAssertion)));
            XmlSecurityException nidEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(signedNameIdSoap));
            nidEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
            nidEx.FailureCode.ShouldBe("CXML_XUA_COMMENT_INJECTION");

            // 2. Inside <saml:Issuer>
            string injectedIssuer = Issuer.Insert(12, injection);
            string issuerAssertion =
                $"<saml:Assertion xmlns:saml=\"{Saml2Ns}\" Version=\"2.0\" ID=\"_inj_iss\" IssueInstant=\"{issued}\">" +
                $"<saml:Issuer>{injectedIssuer}</saml:Issuer>" +
                "<saml:Subject><saml:NameID>dr.jane@hospital.invalid</saml:NameID>" +
                "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/></saml:Subject>" +
                $"<saml:Conditions NotBefore=\"{nb}\" NotOnOrAfter=\"{noa}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>" +
                "</saml:Assertion>";
            byte[] signedIssuerSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(issuerAssertion)));
            XmlSecurityException issEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(signedIssuerSoap));
            issEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
            issEx.FailureCode.ShouldBe("CXML_XUA_COMMENT_INJECTION");

            // 3. Inside <saml:Audience>
            string injectedAudience = Audience.Insert(11, injection);
            string audienceAssertion =
                $"<saml:Assertion xmlns:saml=\"{Saml2Ns}\" Version=\"2.0\" ID=\"_inj_aud\" IssueInstant=\"{issued}\">" +
                $"<saml:Issuer>{Issuer}</saml:Issuer>" +
                "<saml:Subject><saml:NameID>dr.jane@hospital.invalid</saml:NameID>" +
                "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/></saml:Subject>" +
                $"<saml:Conditions NotBefore=\"{nb}\" NotOnOrAfter=\"{noa}\"><saml:AudienceRestriction><saml:Audience>{injectedAudience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>" +
                "</saml:Assertion>";
            byte[] signedAudienceSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(audienceAssertion)));
            XmlSecurityException audEx = ShouldlyTestExtensions.ShouldThrowExact<XmlSecurityException>(() => validator.Validate(signedAudienceSoap));
            audEx.FailureKind.ShouldBe(XmlSecurityFailureKind.InvalidInput);
            audEx.FailureCode.ShouldBe("CXML_XUA_COMMENT_INJECTION");
        }
    }

    private sealed class RecordingSignerTrustPolicy(IEnumerable<X509Certificate2> trustedCerts, DateTimeOffset nowUtc) : IXmlSignerTrustPolicy
    {
        private readonly PinnedCertificateTrustPolicy _inner = new(trustedCerts, enforceValidityWindow: true, timeProvider: new FixedTimeProvider(nowUtc));
        public List<XmlSignerHint> Hints { get; } = [];

        public IReadOnlyList<X509Certificate2> ResolveCandidateCertificates(XmlSignerHint signerHint)
        {
            Hints.Add(signerHint);
            return _inner.ResolveCandidateCertificates(signerHint);
        }

        public XmlTrustDecision EvaluateSigner(X509Certificate2 certificate, XmlSignatureAlgorithm signatureAlgorithm, int minimumRsaKeySizeBits) =>
            _inner.EvaluateSigner(certificate, signatureAlgorithm, minimumRsaKeySizeBits);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class AlwaysAcceptReplayCache : IXmlReplayCache
    {
        public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) =>
            XmlReplayCheckResult.Accepted;
    }
}
