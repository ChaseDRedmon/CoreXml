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
using Xunit;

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

    [Fact]
    public async Task WsSecurityTimestamp_ClockSkewBoundaries_AcceptsWithinSkewAndRejectsOutside()
    {
        TimeSpan skew = TimeSpan.FromMinutes(2);

        // 1. Created at exactly +skew (now + 2m) -> ACCEPTED
        byte[] createdAtPlusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(2))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(7))}</wsu:Expires>");
        using (ValidatedSoapEnvelope ok1 = await WsSecuritySoapProtector.ValidateAsync(createdAtPlusSkew, MakeWsSecValidationOptions(FixedNow, skew)))
        {
            Assert.Equal(FixedNow.AddMinutes(2), ok1.Context.TimestampCreatedUtc);
        }

        // 2. Created at +(skew + 1s) -> REJECTED (CXML_WSSEC_TIMESTAMP_FUTURE)
        byte[] createdPastPlusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(2).AddSeconds(1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(7))}</wsu:Expires>");
        XmlSecurityException futureEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(createdPastPlusSkew, MakeWsSecValidationOptions(FixedNow, skew)));
        Assert.Equal("CXML_WSSEC_TIMESTAMP_FUTURE", futureEx.FailureCode);

        // 3. Expires at -(skew - 1s) (now - 1m59s) -> ACCEPTED (now < expires + 2m)
        byte[] expiresWithinMinusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-5))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(-2).AddSeconds(1))}</wsu:Expires>");
        using (ValidatedSoapEnvelope ok2 = await WsSecuritySoapProtector.ValidateAsync(expiresWithinMinusSkew, MakeWsSecValidationOptions(FixedNow, skew)))
        {
            Assert.Equal(FixedNow.AddMinutes(-2).AddSeconds(1), ok2.Context.TimestampExpiresUtc);
        }

        // 4. Expires at -(skew + 1s) (now - 2m01s) -> REJECTED (CXML_WSSEC_TIMESTAMP_EXPIRED)
        byte[] expiresPastMinusSkew = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-5))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(-2).AddSeconds(-1))}</wsu:Expires>");
        XmlSecurityException expiredEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(expiresPastMinusSkew, MakeWsSecValidationOptions(FixedNow, skew)));
        Assert.Equal("CXML_WSSEC_TIMESTAMP_EXPIRED", expiredEx.FailureCode);

        // 5. Exact boundary nowUtc == Expires with ClockSkew = Zero -> REJECTED (CXML_WSSEC_TIMESTAMP_EXPIRED)
        byte[] exactExpiry = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-5))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow)}</wsu:Expires>");
        XmlSecurityException exactEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(exactExpiry, MakeWsSecValidationOptions(FixedNow, TimeSpan.Zero)));
        Assert.Equal("CXML_WSSEC_TIMESTAMP_EXPIRED", exactEx.FailureCode);
    }

    [Fact]
    public async Task WsSecurityTimestamp_LifetimeOrderCardinalityAndTimezoneViolations_AllFailClosed()
    {
        WsSecuritySoapValidationOptions opts = MakeWsSecValidationOptions(FixedNow, TimeSpan.Zero);

        // 1. MaxTimestampLifetime violation (default is 10m; craft 11m lifetime)
        byte[] overLifetime = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(10))}</wsu:Expires>");
        XmlSecurityException lifeEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(overLifetime, opts));
        Assert.Equal("CXML_WSSEC_INVALID_TIMESTAMP_WINDOW", lifeEx.FailureCode);

        // 2. Expires < Created
        byte[] inverted = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow)}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddSeconds(-30))}</wsu:Expires>");
        XmlSecurityException invEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(inverted, opts));
        Assert.Equal("CXML_WSSEC_INVALID_TIMESTAMP_WINDOW", invEx.FailureCode);

        // 3. Missing <wsu:Created>
        byte[] missingCreated = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires>");
        Assert.Equal("CXML_WSSEC_INVALID_TIMESTAMP",
            (await Assert.ThrowsAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(missingCreated, opts))).FailureCode);

        // 4. Missing <wsu:Expires>
        byte[] missingExpires = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created>");
        Assert.Equal("CXML_WSSEC_INVALID_TIMESTAMP",
            (await Assert.ThrowsAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(missingExpires, opts))).FailureCode);

        // 5. Duplicate <wsu:Created>
        byte[] dupCreated = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Created>{IsoUtc(FixedNow.AddMinutes(-2))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires>");
        Assert.Equal("CXML_WSSEC_INVALID_TIMESTAMP",
            (await Assert.ThrowsAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(dupCreated, opts))).FailureCode);

        // 6. Duplicate <wsu:Expires>
        byte[] dupExpires = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(4))}</wsu:Expires>");
        Assert.Equal("CXML_WSSEC_INVALID_TIMESTAMP",
            (await Assert.ThrowsAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(dupExpires, opts))).FailureCode);

        // 7. Duplicate <wsu:Timestamp> inside <wsse:Security>
        byte[] validSingleTs = await SignCustomTimestampSoap12Async(
            _clientCertA,
            $"<wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires>");
        string dupTsXml = Encoding.UTF8.GetString(validSingleTs).Replace(
            "</wsse:Security>",
            $"<wsu:Timestamp wsu:Id=\"_ts_dup\"><wsu:Created>{IsoUtc(FixedNow.AddMinutes(-1))}</wsu:Created><wsu:Expires>{IsoUtc(FixedNow.AddMinutes(5))}</wsu:Expires></wsu:Timestamp></wsse:Security>",
            StringComparison.Ordinal);
        XmlSecurityException dupTsEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(Encoding.UTF8.GetBytes(dupTsXml), opts));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, dupTsEx.FailureKind);

        // 8. Zoneless timestamp (missing 'Z' or +/-HH:MM) -> REJECTED
        byte[] zoneless = await SignCustomTimestampSoap12Async(
            _clientCertA,
            "<wsu:Created>2026-04-15T11:59:00</wsu:Created><wsu:Expires>2026-04-15T12:05:00</wsu:Expires>");
        Assert.Equal("CXML_WSSEC_INVALID_TIMESTAMP",
            (await Assert.ThrowsAsync<XmlSecurityException>(async () => await WsSecuritySoapProtector.ValidateAsync(zoneless, opts))).FailureCode);

        // 9. Explicit non-Z UTC offset (+02:00) normalizes to UTC properly
        byte[] explicitOffset = await SignCustomTimestampSoap12Async(
            _clientCertA,
            "<wsu:Created>2026-04-15T13:59:00+02:00</wsu:Created><wsu:Expires>2026-04-15T14:05:00+02:00</wsu:Expires>");
        using ValidatedSoapEnvelope offsetOk = await WsSecuritySoapProtector.ValidateAsync(explicitOffset, opts);
        Assert.Equal(new DateTimeOffset(2026, 4, 15, 11, 59, 0, TimeSpan.Zero), offsetOk.Context.TimestampCreatedUtc);
        Assert.Equal(new DateTimeOffset(2026, 4, 15, 12, 5, 0, TimeSpan.Zero), offsetOk.Context.TimestampExpiresUtc);
    }

    [Fact]
    public async Task Soap11Envelope_RejectedFailClosed_ByWsSecurityProtector_AttachmentProcessor_AndMiddleware()
    {
        byte[] soap11Bytes = Encoding.UTF8.GetBytes(
            $"<s:Envelope xmlns:s=\"{Soap11Ns}\" xmlns:a=\"{WsaNs}\">" +
            $"<s:Header><a:Action>{EchoAction}</a:Action><a:To>{EndpointTo}</a:To><a:MessageID>urn:uuid:s11</a:MessageID></s:Header>" +
            "<s:Body><Ping xmlns=\"urn:example:ping\">hi</Ping></s:Body></s:Envelope>");

        // 1. WsSecuritySoapProtector.ProtectAsync rejects SOAP 1.1
        XmlSecurityException protectEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ProtectAsync(soap11Bytes, new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            }));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, protectEx.FailureKind);

        // 2. WsSecuritySoapProtector.ValidateAsync rejects SOAP 1.1
        XmlSecurityException validateEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(soap11Bytes, MakeWsSecValidationOptions(FixedNow)));
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, validateEx.FailureKind);

        // 3. SoapAttachmentProcessor.WriteProtectedMultipartAsync rejects SOAP 1.1
        XmlSecurityException attWriteEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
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
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, attWriteEx.FailureKind);

        // 4. SoapAttachmentProcessor.ValidateMultipartAsync rejects multipart carrying SOAP 1.1 root part
        const string bnd = "soap11-bnd";
        string multipartSoap11 =
            $"--{bnd}\r\nContent-ID: <root@invalid>\r\nContent-Type: application/soap+xml; charset=utf-8\r\n\r\n" +
            Encoding.UTF8.GetString(soap11Bytes) +
            $"\r\n--{bnd}\r\nContent-ID: <att1@invalid>\r\nContent-Type: application/octet-stream\r\n\r\nabc\r\n--{bnd}--\r\n";
        string multipartCt = $"multipart/related; type=\"application/soap+xml\"; start=\"<root@invalid>\"; boundary=\"{bnd}\"";

        XmlSecurityException attValEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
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
        Assert.Equal(XmlSecurityFailureKind.ProfileMismatch, attValEx.FailureKind);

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
            Assert.Equal(HttpStatusCode.BadRequest, resp1.StatusCode);
        }

        using (var req2 = new HttpRequestMessage(HttpMethod.Post, "/att") { Content = new StringContent(multipartSoap11, Encoding.UTF8) })
        {
            req2.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(multipartCt);
            using HttpResponseMessage resp2 = await http.SendAsync(req2);
            Assert.Equal(HttpStatusCode.BadRequest, resp2.StatusCode);
        }

        Assert.Equal(0, Volatile.Read(ref downstreamCalls));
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

    [Fact]
    public void XuaSamlConditions_MissingInvertedSkewBoundariesAndAudienceRestrictions_EnforcedStrictly()
    {
        XuaSamlAssertionValidator zeroSkewValidator = CreateXuaValidator(TimeSpan.Zero);
        XuaSamlAssertionValidator twoMinSkewValidator = CreateXuaValidator(TimeSpan.FromMinutes(2));

        // 1. Missing Conditions -> rejected
        byte[] noCond = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_none", conditionsXml: null))));
        Assert.Throws<XmlSecurityException>(() => zeroSkewValidator.Validate(noCond));

        // 2. Missing NotBefore -> rejected
        string noNbCond = $"<saml:Conditions NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] noNb = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_nonb", noNbCond))));
        Assert.Throws<XmlSecurityException>(() => zeroSkewValidator.Validate(noNb));

        // 3. Missing NotOnOrAfter -> rejected
        string noNoaCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] noNoa = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_nonoa", noNoaCond))));
        Assert.Throws<XmlSecurityException>(() => zeroSkewValidator.Validate(noNoa));

        // 4. NotBefore > NotOnOrAfter -> rejected
        string invertedCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(1))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        byte[] inverted = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_inv", invertedCond))));
        Assert.Throws<XmlSecurityException>(() => twoMinSkewValidator.Validate(inverted));

        // 5. ClockSkew acceptance & boundary rejection
        //    5a. NotBefore = now + 2m (within 2m skew) -> ACCEPTED
        string nbAtSkew = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(2))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        AuthenticatedXuaContext skewOk1 = twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew1", nbAtSkew)))));
        Assert.Equal("_c_skew1", skewOk1.AssertionId);

        //    5b. NotBefore = now + 2m + 1s -> REJECTED
        string nbPastSkew = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(2).AddSeconds(1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        Assert.Throws<XmlSecurityException>(() => twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew2", nbPastSkew))))));

        //    5c. NotOnOrAfter = now - 2m + 1s (within 2m skew) -> ACCEPTED
        string noaWithinSkew = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-10))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(-2).AddSeconds(1))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        AuthenticatedXuaContext skewOk2 = twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew3", noaWithinSkew)))));
        Assert.Equal("_c_skew3", skewOk2.AssertionId);

        //    5d. NotOnOrAfter = now - 2m (exact boundary: now < exp + skew is false) -> REJECTED
        string noaAtBoundary = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-10))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(-2))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        Assert.Throws<XmlSecurityException>(() => twoMinSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_skew4", noaAtBoundary))))));

        // 6. AudienceRestrictions count 0 -> REJECTED
        string zeroAudRestr = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"/>";
        Assert.Throws<XmlSecurityException>(() => zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_aud0", zeroAudRestr))))));

        // 7. AudienceRestrictions count 2 -> REJECTED (CXML_XUA_INVALID_CONDITIONS)
        string twoAudRestr =
            $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            $"<saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>" +
            $"<saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>" +
            "</saml:Conditions>";
        XmlSecurityException twoAudEx = Assert.Throws<XmlSecurityException>(() =>
            zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_aud2", twoAudRestr))))));
        Assert.Equal("CXML_XUA_INVALID_CONDITIONS", twoAudEx.FailureCode);

        // 8. Multiple <Audience> entries inside single <AudienceRestriction>: one matching -> ACCEPTED; none matching -> REJECTED
        string multiAudMatch =
            $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            $"<saml:AudienceRestriction><saml:Audience>https://other.invalid/svc</saml:Audience><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction>" +
            "</saml:Conditions>";
        AuthenticatedXuaContext multiAudOk = zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_maud_ok", multiAudMatch)))));
        Assert.Equal("_c_maud_ok", multiAudOk.AssertionId);

        string multiAudMiss =
            $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-1))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            "<saml:AudienceRestriction><saml:Audience>https://other1.invalid/svc</saml:Audience><saml:Audience>https://other2.invalid/svc</saml:Audience></saml:AudienceRestriction>" +
            "</saml:Conditions>";
        Assert.Equal("CXML_XUA_INVALID_AUDIENCE",
            Assert.Throws<XmlSecurityException>(() => zeroSkewValidator.Validate(WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_c_maud_no", multiAudMiss)))))).FailureCode);
    }

    [Fact]
    public void XuaSubjectConfirmation_CardinalityWindowMethod_HokModesSources_AndSenderVouchesTrustPolicy()
    {
        string validCond = $"<saml:Conditions NotBefore=\"{IsoUtc(FixedNow.AddMinutes(-5))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(10))}\"><saml:AudienceRestriction><saml:Audience>{Audience}</saml:Audience></saml:AudienceRestriction></saml:Conditions>";
        XuaSamlAssertionValidator bearerValidator = CreateXuaValidator();

        // 1. Missing SubjectConfirmation -> CXML_XUA_INVALID_SUBJECT_CONFIRMATION
        byte[] noSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_0", validCond, "<saml:Subject><saml:NameID>u1</saml:NameID></saml:Subject>"))));
        Assert.Equal("CXML_XUA_INVALID_SUBJECT_CONFIRMATION", Assert.Throws<XmlSecurityException>(() => bearerValidator.Validate(noSc)).FailureCode);

        // 2. Multiple SubjectConfirmations -> CXML_XUA_INVALID_SUBJECT_CONFIRMATION
        byte[] twoSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_2", validCond,
                "<saml:Subject><saml:NameID>u1</saml:NameID>" +
                "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/>" +
                "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"/>" +
                "</saml:Subject>"))));
        Assert.Equal("CXML_XUA_INVALID_SUBJECT_CONFIRMATION", Assert.Throws<XmlSecurityException>(() => bearerValidator.Validate(twoSc)).FailureCode);

        // 3. Expired SubjectConfirmationData/@NotOnOrAfter -> CXML_XUA_CONFIRMATION_EXPIRED
        byte[] expiredSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_exp", validCond,
                $"<saml:Subject><saml:NameID>u1</saml:NameID><saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"><saml:SubjectConfirmationData NotOnOrAfter=\"{IsoUtc(FixedNow)}\"/></saml:SubjectConfirmation></saml:Subject>"))));
        Assert.Equal("CXML_XUA_CONFIRMATION_EXPIRED", Assert.Throws<XmlSecurityException>(() => bearerValidator.Validate(expiredSc)).FailureCode);

        // 4. Future SubjectConfirmationData/@NotBefore -> CXML_XUA_CONFIRMATION_NOT_YET_VALID
        byte[] futureSc = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_fut", validCond,
                $"<saml:Subject><saml:NameID>u1</saml:NameID><saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:bearer\"><saml:SubjectConfirmationData NotBefore=\"{IsoUtc(FixedNow.AddSeconds(10))}\" NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\"/></saml:SubjectConfirmation></saml:Subject>"))));
        Assert.Equal("CXML_XUA_CONFIRMATION_NOT_YET_VALID", Assert.Throws<XmlSecurityException>(() => bearerValidator.Validate(futureSc)).FailureCode);

        // 5. Wrong confirmation Method URI -> rejected
        byte[] wrongMethod = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(
            BuildAssertionXml("_sc_badm", validCond,
                "<saml:Subject><saml:NameID>u1</saml:NameID><saml:SubjectConfirmation Method=\"urn:example:unknown-method\"/></saml:Subject>"))));
        Assert.Equal("CXML_XUA_NON_BEARER_CONFIRMATION", Assert.Throws<XmlSecurityException>(() => bearerValidator.Validate(wrongMethod)).FailureCode);

        // 6. HolderOfKeyMatchMode: PublicKey vs CertificateThumbprint using two distinct certs with the SAME RSA public key!
        Assert.NotEqual(
            _clientCertA.GetCertHashString(HashAlgorithmName.SHA256),
            _clientCertBSameKey.GetCertHashString(HashAlgorithmName.SHA256),
            StringComparer.Ordinal);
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
        Assert.Equal(Saml2SubjectConfirmationMethods.HolderOfKey, pubOk.ConfirmationMethod);

        Assert.Equal("CXML_XUA_HOK_PROOF_MISMATCH",
            Assert.Throws<XmlSecurityException>(() => hokThumbVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertBSameKey })).FailureCode);

        // Exact cert (_clientCertA): CertificateThumbprint accepts!
        AuthenticatedXuaContext thumbOk = hokThumbVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertA });
        Assert.Equal("_sc_hok", thumbOk.AssertionId);

        // 7. AllowedHolderOfKeyProofSources filtering
        XuaSamlAssertionValidator tlsOnlyVal = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.HolderOfKey,
            proofSources: HolderOfKeyProofSources.TlsClientCertificate);
        Assert.Equal("CXML_XUA_HOK_MISSING_PROOF",
            Assert.Throws<XmlSecurityException>(() => tlsOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { SoapMessageSignerCertificate = _clientCertA })).FailureCode);
        Assert.Equal("_sc_hok", tlsOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertA }).AssertionId);

        XuaSamlAssertionValidator soapSigOnlyVal = CreateXuaValidator(
            methods: Saml2SubjectConfirmationMethods.HolderOfKey,
            proofSources: HolderOfKeyProofSources.SoapMessageSignature);
        Assert.Equal("CXML_XUA_HOK_MISSING_PROOF",
            Assert.Throws<XmlSecurityException>(() => soapSigOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { TlsClientCertificate = _clientCertA })).FailureCode);
        Assert.Equal("_sc_hok", soapSigOnlyVal.Validate(hokEnvelope, new XuaProofOfPossession { SoapMessageSignerCertificate = _clientCertA }).AssertionId);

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
        Assert.Equal(Saml2SubjectConfirmationMethods.SenderVouches, svOk.ConfirmationMethod);

        // Untrusted attesting entity -> REJECTED (CXML_XUA_SV_UNTRUSTED_ATTESTING_ENTITY)
        Assert.Equal("CXML_XUA_SV_UNTRUSTED_ATTESTING_ENTITY",
            Assert.Throws<XmlSecurityException>(() => svTrustValidator.Validate(svEnvelope, new XuaProofOfPossession
            {
                SoapMessageSignerCertificate = _otherCert,
                SignedAssertionIds = ["_sc_sv1"],
            })).FailureCode);

        // Missing SoapMessageSignerCertificate when attesting trust policy is configured -> REJECTED (CXML_XUA_SV_ATTESTING_CERT_REQUIRED)
        var signerOnlySummary = new XmlVerifiedSigner(
            _clientCertA.Subject,
            _clientCertA.GetCertHashString(HashAlgorithmName.SHA256),
            FixedNow.AddDays(-1),
            FixedNow.AddDays(10));
        Assert.Equal("CXML_XUA_SV_ATTESTING_CERT_REQUIRED",
            Assert.Throws<XmlSecurityException>(() => svTrustValidator.Validate(svEnvelope, new XuaProofOfPossession
            {
                SoapMessageSigner = signerOnlySummary,
                SignedAssertionIds = ["_sc_sv1"],
            })).FailureCode);
    }

    [Fact]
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
        Assert.Throws<XmlSecurityException>(() => validator.Validate(wrapExtensions));

        // 2. Clone-and-wrap signed assertion inside <Wrapper> inside <wsse:Security> (alone, no direct assertion)
        byte[] wrapOnly = WrapInSoap12Security($"<Wrapper xmlns=\"urn:example:w\">{signedAssertion}</Wrapper>");
        Assert.Throws<XmlSecurityException>(() => validator.Validate(wrapOnly));

        // 3. Clone-and-wrap signed assertion inside <saml:Advice> of an outer unsigned evil assertion!
        string evilWithAdvice = evilUnsignedAssertion.Replace(
            "</saml:Assertion>",
            $"<saml:Advice>{signedAssertion}</saml:Advice></saml:Assertion>",
            StringComparison.Ordinal);
        Assert.Throws<XmlSecurityException>(() => validator.Validate(WrapInSoap12Security(evilWithAdvice)));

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
        Assert.Throws<XmlSecurityException>(() => validator.Validate(WrapInSoap12Security(doc.OuterXml)));

        // 5. Duplicate <saml:Assertion> inside <wsse:Security>
        string secondSigned = Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_xsw_second", validCond)));
        Assert.Throws<XmlSecurityException>(() => validator.Validate(WrapInSoap12Security(signedAssertion + secondSigned)));

        // 6. Duplicate ID attribute elsewhere in envelope
        byte[] dupIdBody = WrapInSoap12Security(signedAssertion, "<Decoy xmlns=\"urn:example:p\" ID=\"_xsw_orig\"/>");
        XmlSecurityException dupIdEx = Assert.Throws<XmlSecurityException>(() => validator.Validate(dupIdBody));
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, dupIdEx.FailureKind);
    }

    [Fact]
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
        Assert.True(principal.Identity?.IsAuthenticated);
        Assert.Equal("dr.jane@hospital.invalid", principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal("Dr. Ada Lovelace", principal.FindFirstValue("urn:oasis:names:tc:xspa:1.0:subject:subject-id"));
        Assert.Contains("TREATMENT", principal.FindFirstValue("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse") ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("112247003", principal.FindFirstValue("urn:oasis:names:tc:xacml:2.0:role") ?? string.Empty, StringComparison.Ordinal);
        Assert.Equal("urn:oid:2.16.840.1.113883.3.72.5.9.1", principal.FindFirstValue("urn:ihe:iti:xca:2010:homeCommunityId"));
        Assert.Equal("urn:oasis:names:tc:SAML:2.0:ac:classes:TLSClient", principal.FindFirstValue(ClaimTypes.AuthenticationMethod));
        Assert.False(string.IsNullOrEmpty(principal.FindFirstValue(ClaimTypes.AuthenticationInstant)));
    }

    // =========================================================================
    // 3. SwA / MTOM Malformed Transfer Encodings
    // =========================================================================

    [Fact]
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
        Assert.Contains(b64Payload, validWire, StringComparison.Ordinal);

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
            XmlSecurityException ex = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
                await SoapAttachmentProcessor.ValidateMultipartAsync(
                    new MemoryStream(Encoding.UTF8.GetBytes(corrupted)),
                    ct,
                    valOpts));
            Assert.Equal("CXML_ATT_INVALID_BASE64", ex.FailureCode);
        }

        // 2. Unsupported Content-Transfer-Encoding (quoted-printable) -> CXML_ATT_UNSUPPORTED_TRANSFER_ENCODING
        string qpWire = validWire.Replace("Content-Transfer-Encoding: base64", "Content-Transfer-Encoding: quoted-printable", StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(validWire, qpWire, StringComparer.Ordinal);
        XmlSecurityException qpEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await SoapAttachmentProcessor.ValidateMultipartAsync(
                new MemoryStream(Encoding.UTF8.GetBytes(qpWire)),
                ct,
                valOpts));
        Assert.Equal("CXML_ATT_UNSUPPORTED_TRANSFER_ENCODING", qpEx.FailureCode);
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

    [Theory]
    [InlineData(Saml2SubjectConfirmationMethods.Bearer)]
    [InlineData(Saml2SubjectConfirmationMethods.HolderOfKey)]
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
        Assert.NotEmpty(recordingSoapPolicy.Hints);
        Assert.True(CryptographicOperations.FixedTimeEquals(recordingSoapPolicy.Hints[0].RawCertificateDer.Span, _clientCertA.RawData));
        Assert.All(recordingSoapPolicy.Hints, hint =>
            Assert.False(CryptographicOperations.FixedTimeEquals(hint.RawCertificateDer.Span, _idpCert.RawData)));

        Assert.Equal(_clientCertA.GetCertHashString(HashAlgorithmName.SHA256), validated.Context.Signer.ThumbprintSha256);
        Assert.NotNull(validated.Context.XuaContext);
        Assert.Equal(assertionId, validated.Context.XuaContext!.AssertionId);
        Assert.Equal(confirmationMethod, validated.Context.XuaContext.ConfirmationMethod);
        Assert.Equal(_idpCert.GetCertHashString(HashAlgorithmName.SHA256), validated.Context.XuaContext.Signer.ThumbprintSha256);
        Assert.Equal("dr.alice@hospital.invalid", validated.Context.Principal.FindFirstValue(ClaimTypes.NameIdentifier));
    }

    [Theory]
    [InlineData(Saml2SubjectConfirmationMethods.Bearer)]
    [InlineData(Saml2SubjectConfirmationMethods.HolderOfKey)]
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
        Assert.Contains(assertionA, signedAXml, StringComparison.Ordinal);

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
        XmlSecurityException diffIdEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(swappedDiffId, MakeValidationOptions()));
        Assert.Equal("CXML_SEC_UNEXPECTED_REFERENCE_URI", diffIdEx.FailureCode);

        // 2. Same-ID swap -> rejected with CXML_SEC_REFERENCE_DIGEST_MISMATCH
        byte[] swappedSameId = Encoding.UTF8.GetBytes(signedAXml.Replace(assertionA, assertionBSameId, StringComparison.Ordinal));
        XmlSecurityException sameIdEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(swappedSameId, MakeValidationOptions()));
        Assert.Equal("CXML_SEC_REFERENCE_DIGEST_MISMATCH", sameIdEx.FailureCode);
    }

    [Fact]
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

        XmlSecurityException stripEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(strippedEnvelope, MakeOptions()));
        Assert.Equal("CXML_SEC_REFERENCE_COUNT_MISMATCH", stripEx.FailureCode);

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

        XmlSecurityException injectEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(injectedEnvelope, MakeOptions()));
        Assert.Equal("CXML_SEC_REFERENCE_COUNT_MISMATCH", injectEx.FailureCode);
    }

    [Fact]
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
            Assert.Equal("_burn_initial", initialOk.Context.XuaContext!.AssertionId);
        }
        Assert.Equal(1, xuaReplayCache.Count);

        // Step 2: Attacker splices victim's fresh assertion into the already-replayed SOAP envelope.
        // Must fail at Stage 5 (CXML_WSSEC_REPLAY_DETECTED) and MUST NOT record "_burn_victim_fresh" in xuaReplayCache!
        byte[] splicedReplay = Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(replayedEnvelope).Replace(attackerAssertion, victimFreshAssertion, StringComparison.Ordinal));

        XmlSecurityException replayEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(splicedReplay, MakeValidationOptions()));
        Assert.Equal("CXML_WSSEC_REPLAY_DETECTED", replayEx.FailureCode);
        Assert.Equal(1, xuaReplayCache.Count);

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
            Assert.Equal("_burn_victim_fresh", victimOk.Context.XuaContext!.AssertionId);
            Assert.Equal("dr.victim@hospital.invalid", victimOk.Context.Principal.FindFirstValue(ClaimTypes.NameIdentifier));
        }
        Assert.Equal(2, xuaReplayCache.Count);

        // Step 4: Reusing victim's assertion in a third distinct SOAP envelope now fails with XUA replay detection.
        byte[] victimReplayEnvelope = await WsSecuritySoapProtector.ProtectAsync(
            BuildUnsignedSoap12WithWsa(victimFreshAssertion, messageId: "urn:uuid:burn-msg-3"),
            new WsSecuritySoapProtectionOptions
            {
                Profile = profile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(_clientCertA),
                TimeProvider = new FixedTimeProvider(FixedNow),
            });

        XmlSecurityException xuaReplayEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(victimReplayEnvelope, MakeValidationOptions()));
        Assert.Equal("CXML_XUA_REPLAY_DETECTED", xuaReplayEx.FailureCode);
    }

    [Fact]
    public void P30_M07_MaxAssertionLifetime_ExpiredTlsCertHoK_AndMinHeapReplayCache()
    {
        // 1. Constructor bounds on MaxAssertionLifetime
        Assert.Throws<ArgumentOutOfRangeException>(() => new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([_clientCertA], enforceValidityWindow: true, timeProvider: new FixedTimeProvider(FixedNow)),
            ValidIssuers = [Issuer],
            ValidAudiences = [Audience],
            TimeProvider = new FixedTimeProvider(FixedNow),
            MaxAssertionLifetime = TimeSpan.Zero,
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XuaSamlAssertionValidator(new XuaSamlValidationOptions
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
        Assert.Equal("CXML_XUA_INVALID_LIFETIME", Assert.Throws<XmlSecurityException>(() => defaultValidator.Validate(twoHourSoap)).FailureCode);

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
        Assert.Equal("CXML_XUA_INVALID_LIFETIME", Assert.Throws<XmlSecurityException>(() => tenMinValidator.Validate(fifteenMinSoap)).FailureCode);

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
        Assert.Equal("CXML_XUA_HOK_PROOF_MISMATCH", Assert.Throws<XmlSecurityException>(() =>
            hokTlsValidator.Validate(expiredHokSoap, new XuaProofOfPossession { TlsClientCertificate = expiredTlsCert })).FailureCode);

        string futureSubj =
            "<saml:Subject><saml:NameID>tls-user</saml:NameID>" +
            "<saml:SubjectConfirmation Method=\"urn:oasis:names:tc:SAML:2.0:cm:holder-of-key\">" +
            $"<saml:SubjectConfirmationData NotOnOrAfter=\"{IsoUtc(FixedNow.AddMinutes(5))}\">" +
            $"<ds:KeyInfo xmlns:ds=\"http://www.w3.org/2000/09/xmldsig#\"><ds:X509Data><ds:X509Certificate>{Convert.ToBase64String(futureTlsCert.RawData)}</ds:X509Certificate></ds:X509Data></ds:KeyInfo>" +
            "</saml:SubjectConfirmationData></saml:SubjectConfirmation></saml:Subject>";
        byte[] futureHokSoap = WrapInSoap12Security(Encoding.UTF8.GetString(SignSamlAssertion(BuildAssertionXml("_m07_fut_tls", validCond, futureSubj))));
        Assert.Equal("CXML_XUA_HOK_PROOF_MISMATCH", Assert.Throws<XmlSecurityException>(() =>
            hokTlsValidator.Validate(futureHokSoap, new XuaProofOfPossession { TlsClientCertificate = futureTlsCert })).FailureCode);

        // 4. BoundedMemoryReplayCache min-heap: fast O(1) rejection when full, selective eviction on expiry, safe re-insertion.
        var cache = new BoundedMemoryReplayCache(maxEntries: 4);
        Assert.Equal(XmlReplayCheckResult.Accepted, cache.CheckAndRecord("k1", FixedNow.AddSeconds(10), FixedNow));
        Assert.Equal(XmlReplayCheckResult.Accepted, cache.CheckAndRecord("k2", FixedNow.AddSeconds(30), FixedNow));
        Assert.Equal(XmlReplayCheckResult.Accepted, cache.CheckAndRecord("k3", FixedNow.AddSeconds(60), FixedNow));
        Assert.Equal(XmlReplayCheckResult.Accepted, cache.CheckAndRecord("k4", FixedNow.AddSeconds(90), FixedNow));
        Assert.Equal(XmlReplayCheckResult.Unavailable, cache.CheckAndRecord("k5", FixedNow.AddSeconds(120), FixedNow));
        Assert.Equal(XmlReplayCheckResult.Replayed, cache.CheckAndRecord("k1", FixedNow.AddSeconds(120), FixedNow));

        // Re-insert k1 after it expires, verify stale heap entry for k1's old expiry does not evict new k1!
        DateTimeOffset t15 = FixedNow.AddSeconds(15);
        Assert.Equal(XmlReplayCheckResult.Accepted, cache.CheckAndRecord("k1", FixedNow.AddSeconds(120), t15));
        // Now advance past k2 (30s): k2 evicts, k1 (120s) stays live!
        DateTimeOffset t35 = FixedNow.AddSeconds(35);
        Assert.Equal(XmlReplayCheckResult.Accepted, cache.CheckAndRecord("k5", FixedNow.AddSeconds(120), t35));
        Assert.Equal(XmlReplayCheckResult.Replayed, cache.CheckAndRecord("k1", FixedNow.AddSeconds(180), t35));
        // k1, k3, k4, k5 remain live so cache is full again (4/4).
        Assert.Equal(XmlReplayCheckResult.Unavailable, cache.CheckAndRecord("k2", FixedNow.AddSeconds(180), t35));
    }

    [Fact]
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
        Assert.True(sigIdx >= 0 && kiIdx > sigIdx && kiClose > kiIdx);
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

        Assert.True(validated.Context.SoapBodyIsProtected);
        Assert.True(validated.Context.WasEncrypted);
        Assert.Contains("hello-ste", Encoding.UTF8.GetString(validated.VerifiedBodyUtf8.Span), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(XuaVerificationMode.SingleVerify)]
    [InlineData(XuaVerificationMode.DualVerify)]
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
            XmlSecurityException nidEx = Assert.Throws<XmlSecurityException>(() => validator.Validate(signedNameIdSoap));
            Assert.Equal(XmlSecurityFailureKind.InvalidInput, nidEx.FailureKind);
            Assert.Equal("CXML_XUA_COMMENT_INJECTION", nidEx.FailureCode);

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
            XmlSecurityException issEx = Assert.Throws<XmlSecurityException>(() => validator.Validate(signedIssuerSoap));
            Assert.Equal(XmlSecurityFailureKind.InvalidInput, issEx.FailureKind);
            Assert.Equal("CXML_XUA_COMMENT_INJECTION", issEx.FailureCode);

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
            XmlSecurityException audEx = Assert.Throws<XmlSecurityException>(() => validator.Validate(signedAudienceSoap));
            Assert.Equal(XmlSecurityFailureKind.InvalidInput, audEx.FailureKind);
            Assert.Equal("CXML_XUA_COMMENT_INJECTION", audEx.FailureCode);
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
