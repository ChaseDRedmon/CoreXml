using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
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

internal static class WsSecTestNames
{
    internal const string Ns = "urn:example:wssec:service";
    internal const string EchoAction = "urn:example:wssec:service/Echo";
    internal const string EchoReplyAction = "urn:example:wssec:service/EchoReply";
    internal const string FaultAction = "urn:example:wssec:service/TriggerFault";
    internal const string Soap12Ns = "http://www.w3.org/2003/05/soap-envelope";
    internal const string WsaNs = "http://www.w3.org/2005/08/addressing";
    internal const string WsseNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd";
    internal const string WsuNs = "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd";
}

[MessageContract(IsWrapped = false)]
public sealed class WsSecRequestMessage
{
    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest Body { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class WsSecReplyMessage
{
    [MessageBodyMember(Name = "EchoReceipt", Namespace = WsSecTestNames.Ns)]
    public string Value { get; set; } = null!;
}

[ServiceContract(Namespace = WsSecTestNames.Ns)]
public interface IWsSecStockService
{
    [OperationContract(Action = WsSecTestNames.EchoAction, ReplyAction = WsSecTestNames.EchoReplyAction)]
    [XmlSerializerFormat]
    WsSecReplyMessage Echo(WsSecRequestMessage request);

    [OperationContract(Action = WsSecTestNames.FaultAction)]
    [XmlSerializerFormat]
    WsSecReplyMessage TriggerFault(WsSecRequestMessage request);
}

[ServiceContract(Namespace = WsSecTestNames.Ns)]
public interface IWsSecReflectionService
{
    [OperationContract(Action = WsSecTestNames.EchoAction, ReplyAction = WsSecTestNames.EchoReplyAction)]
    [XmlSerializerFormat]
    [UseSystemTextXml]
    WsSecReplyMessage Echo(WsSecRequestMessage request);

    [OperationContract(Action = WsSecTestNames.FaultAction)]
    [XmlSerializerFormat]
    [UseSystemTextXml]
    WsSecReplyMessage TriggerFault(WsSecRequestMessage request);
}

[ServiceContract(Namespace = WsSecTestNames.Ns)]
public interface IWsSecGeneratedService
{
    [OperationContract(Action = WsSecTestNames.EchoAction, ReplyAction = WsSecTestNames.EchoReplyAction)]
    [XmlSerializerFormat]
    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    WsSecReplyMessage Echo(WsSecRequestMessage request);

    [OperationContract(Action = WsSecTestNames.FaultAction)]
    [XmlSerializerFormat]
    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    WsSecReplyMessage TriggerFault(WsSecRequestMessage request);
}

public sealed class WsSecRecorder
{
    private int _calls;
    public int Calls => Volatile.Read(ref _calls);
    public string? LastSignerThumbprint { get; set; }
    public string? LastVerifiedAction { get; set; }
    public string? LastVerifiedTo { get; set; }
    public string? LastVerifiedMessageId { get; set; }
    public string? LastBodyIdExtension { get; set; }
    public bool? LastBodyWasProtected { get; set; }
    public bool? LastWasEncrypted { get; set; }
    public string? LastXuaAssertionId { get; set; }

    public void Reset()
    {
        Interlocked.Exchange(ref _calls, 0);
        LastSignerThumbprint = null;
        LastVerifiedAction = null;
        LastVerifiedTo = null;
        LastVerifiedMessageId = null;
        LastBodyIdExtension = null;
        LastBodyWasProtected = null;
        LastWasEncrypted = null;
        LastXuaAssertionId = null;
    }

    public void Increment() => Interlocked.Increment(ref _calls);
}

public sealed class WsSecDispatchService(IHttpContextAccessor accessor, WsSecRecorder recorder)
    : IWsSecStockService, IWsSecReflectionService, IWsSecGeneratedService
{
    public WsSecReplyMessage Echo(WsSecRequestMessage request)
    {
        recorder.Increment();
        HttpContext http = accessor.HttpContext ?? throw new InvalidOperationException("Missing HttpContext.");
        AuthenticatedWsSecurityContext auth = http.Features.Get<AuthenticatedWsSecurityContext>()
            ?? throw new InvalidOperationException("Missing AuthenticatedWsSecurityContext.");
        if (!auth.SoapBodyIsProtected)
            throw new InvalidOperationException("Expected SoapBodyIsProtected == true.");

        recorder.LastSignerThumbprint = auth.Signer.ThumbprintSha256;
        recorder.LastVerifiedAction = auth.VerifiedAction;
        recorder.LastVerifiedTo = auth.VerifiedTo;
        recorder.LastVerifiedMessageId = auth.VerifiedMessageId;
        recorder.LastBodyIdExtension = request.Body.Id?.Extension;
        recorder.LastBodyWasProtected = auth.SoapBodyIsProtected;
        recorder.LastWasEncrypted = auth.WasEncrypted;
        recorder.LastXuaAssertionId = auth.XuaContext?.AssertionId;

        return new WsSecReplyMessage
        {
            Value = $"{request.Body.Id?.Extension}|{auth.Signer.ThumbprintSha256[..12]}|enc={auth.WasEncrypted}",
        };
    }

    public WsSecReplyMessage TriggerFault(WsSecRequestMessage request)
    {
        recorder.Increment();
        _ = request;
        throw new FaultException(new FaultReason("Synthetic protected business fault"), new FaultCode("Sender"));
    }
}

public sealed class WsSecuritySoapEndToEndTests
{
    [Theory]
    [InlineData(WsSecurityProtectionMode.SignedOnly)]
    [InlineData(WsSecurityProtectionMode.SignThenEncrypt)]
    public async Task StockReflectionAndGenerated_Bidirectional_SignedAndEncrypted_IncludingFaults(WsSecurityProtectionMode mode)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);

        using var clientRsa = RSA.Create(2048);
        using var serverRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=client.wssec.invalid", now);
        using X509Certificate2 serverCert = CreateSelfSigned(serverRsa, "CN=server.wssec.invalid", now);

        WsSecuritySoapProfile requestProfile = mode == WsSecurityProtectionMode.SignedOnly
            ? WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1
            : WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1;
        WsSecuritySoapProfile replyProfile = mode == WsSecurityProtectionMode.SignedOnly
            ? WsSecuritySoapProfile.Soap12ReplySignedBodyAndTimestampV1
            : WsSecuritySoapProfile.Soap12ReplySignedAndEncryptedBodyV1;

        var audits = new ConcurrentQueue<SoapSecurityAuditEvent>();
        var recorder = new WsSecRecorder();

        var serverValidationOptions = new WsSecuritySoapValidationOptions
        {
            Profile = requestProfile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            DecryptionKeyResolver = mode == WsSecurityProtectionMode.SignThenEncrypt
                ? StaticRsaDecryptionKeyResolver.FromCertificate(serverCert, "server-enc")
                : null,
            ReplayCache = new BoundedMemoryReplayCache(128),
            TimeProvider = clock,
            AllowedActions = [WsSecTestNames.EchoAction, WsSecTestNames.FaultAction],
            AuditCallback = audits.Enqueue,
            ResponseProtection = new WsSecuritySoapProtectionOptions
            {
                Profile = replyProfile,
                SigningCredentials = XmlSigningCredentials.FromCertificate(serverCert),
                EncryptionRecipient = mode == WsSecurityProtectionMode.SignThenEncrypt
                    ? XmlEncryptionRecipient.FromCertificate(clientCert, "client-enc")
                    : null,
                TimeProvider = clock,
            },
        };

        var clientProtectOptions = new WsSecuritySoapProtectionOptions
        {
            Profile = requestProfile,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            EncryptionRecipient = mode == WsSecurityProtectionMode.SignThenEncrypt
                ? XmlEncryptionRecipient.FromCertificate(serverCert, "server-enc")
                : null,
            TimeProvider = clock,
        };

        var clientReplyValidationOptions = new WsSecuritySoapValidationOptions
        {
            Profile = replyProfile,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([serverCert], enforceValidityWindow: true, timeProvider: clock),
            DecryptionKeyResolver = mode == WsSecurityProtectionMode.SignThenEncrypt
                ? StaticRsaDecryptionKeyResolver.FromCertificate(clientCert, "client-enc")
                : null,
            ReplayCache = new BoundedMemoryReplayCache(128),
            TimeProvider = clock,
        };

        await using WebApplication app = await StartHostAsync(serverValidationOptions, recorder);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        Iti55PatientDiscoveryRequest payloadDto = TefcaSyntheticFixtures.CreateIti55Request();
        string bodyXml = System.Text.Xml.XmlSerializer.Serialize(payloadDto, CarequalityXmlContext.Default);
        string expectedExt = payloadDto.Id!.Extension!;
        string clientThumb = Convert.ToHexString(SHA256.HashData(clientCert.RawDataMemory.Span));
        string serverThumb = Convert.ToHexString(SHA256.HashData(serverCert.RawDataMemory.Span));

        foreach (string dispatchMode in new[] { "stock", "reflection", "generated" })
        {
            recorder.Reset();
            var endpoint = new Uri(new Uri(app.Urls.Single()), "/" + dispatchMode);
            string msgId = $"urn:uuid:req-{mode}-{dispatchMode}";

            byte[] plainRequest = BuildPlainSoap12(endpoint, WsSecTestNames.EchoAction, msgId, bodyXml);
            byte[] protectedRequest = await WsSecuritySoapProtector.ProtectAsync(plainRequest, clientProtectOptions);

            string wireReqStr = Encoding.UTF8.GetString(protectedRequest);
            if (mode == WsSecurityProtectionMode.SignThenEncrypt)
            {
                Assert.Contains("EncryptedData", wireReqStr, StringComparison.Ordinal);
                Assert.DoesNotContain(expectedExt, wireReqStr, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain("EncryptedData", wireReqStr, StringComparison.Ordinal);
                Assert.Contains(expectedExt, wireReqStr, StringComparison.Ordinal);
            }

            using HttpResponseMessage response = await SendSoap12BytesAsync(http, endpoint, WsSecTestNames.EchoAction, protectedRequest);
            string respTextForDiag = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"dispatchMode={dispatchMode}, status={response.StatusCode}, body={respTextForDiag}");
            Assert.Equal(1, recorder.Calls);
            Assert.Equal(clientThumb, recorder.LastSignerThumbprint);
            Assert.Equal(WsSecTestNames.EchoAction, recorder.LastVerifiedAction);
            Assert.Equal(endpoint.AbsoluteUri, recorder.LastVerifiedTo);
            Assert.Equal(msgId, recorder.LastVerifiedMessageId);
            Assert.Equal(expectedExt, recorder.LastBodyIdExtension);
            Assert.True(recorder.LastBodyWasProtected);
            Assert.Equal(mode == WsSecurityProtectionMode.SignThenEncrypt, recorder.LastWasEncrypted);

            byte[] protectedReplyBytes = await response.Content.ReadAsByteArrayAsync();
            string wireReplyStr = Encoding.UTF8.GetString(protectedReplyBytes);
            if (mode == WsSecurityProtectionMode.SignThenEncrypt)
            {
                Assert.Contains("EncryptedData", wireReplyStr, StringComparison.Ordinal);
                Assert.DoesNotContain(expectedExt, wireReplyStr, StringComparison.Ordinal);
            }

            using ValidatedSoapEnvelope validatedReply = await WsSecuritySoapProtector.ValidateAsync(protectedReplyBytes, clientReplyValidationOptions);
            Assert.Equal(serverThumb, validatedReply.Context.Signer.ThumbprintSha256);
            Assert.Equal(WsSecTestNames.EchoReplyAction, validatedReply.Context.VerifiedAction);
            Assert.Equal(msgId, validatedReply.Context.VerifiedRelatesTo);
            Assert.True(validatedReply.Context.SoapBodyIsProtected);
            Assert.Equal(mode == WsSecurityProtectionMode.SignThenEncrypt, validatedReply.Context.WasEncrypted);
            string decryptedReplyBody = Encoding.UTF8.GetString(validatedReply.VerifiedBodyUtf8.Span);
            Assert.Contains($"{expectedExt}|{clientThumb[..12]}|enc={mode == WsSecurityProtectionMode.SignThenEncrypt}", decryptedReplyBody, StringComparison.Ordinal);
        }

        // Also test a protected SOAP 1.2 Fault response over /generated!
        recorder.Reset();
        var faultEndpoint = new Uri(new Uri(app.Urls.Single()), "/generated");
        string faultMsgId = $"urn:uuid:fault-{mode}";
        byte[] faultReq = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(faultEndpoint, WsSecTestNames.FaultAction, faultMsgId, bodyXml),
            clientProtectOptions);

        using HttpResponseMessage faultResp = await SendSoap12BytesAsync(http, faultEndpoint, WsSecTestNames.FaultAction, faultReq);
        Assert.Equal(HttpStatusCode.InternalServerError, faultResp.StatusCode);
        Assert.Equal(1, recorder.Calls);
        byte[] faultBytes = await faultResp.Content.ReadAsByteArrayAsync();
        if (mode == WsSecurityProtectionMode.SignThenEncrypt)
        {
            Assert.Contains("EncryptedData", Encoding.UTF8.GetString(faultBytes), StringComparison.Ordinal);
            Assert.DoesNotContain("Synthetic protected business fault", Encoding.UTF8.GetString(faultBytes), StringComparison.Ordinal);
        }

        using ValidatedSoapEnvelope validatedFault = await WsSecuritySoapProtector.ValidateAsync(faultBytes, clientReplyValidationOptions);
        Assert.Equal(serverThumb, validatedFault.Context.Signer.ThumbprintSha256);
        Assert.Equal(faultMsgId, validatedFault.Context.VerifiedRelatesTo);
        string faultBody = Encoding.UTF8.GetString(validatedFault.VerifiedBodyUtf8.Span);
        Assert.Contains("Synthetic protected business fault", faultBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task P30_M05a_ResponseProtectionOverflow_WritesPrivacySafeSoap12FaultAndAudit()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var clientRsa = RSA.Create(2048);
        using var serverRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=m05a-client.invalid", now);
        using X509Certificate2 serverCert = CreateSelfSigned(serverRsa, "CN=m05a-server.invalid", now);

        byte[] plainRequest = BuildPlainSoap12(new Uri("https://example.invalid/wssec"), WsSecTestNames.EchoAction, "urn:uuid:m05a-req", "<Ping xmlns=\"urn:example:p\">ok</Ping>");
        byte[] protectedRequest = await WsSecuritySoapProtector.ProtectAsync(
            plainRequest,
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                TimeProvider = clock,
            });

        var audits = new List<SoapSecurityAuditEvent>();
        var middleware = new WsSecuritySoapMiddleware(
            async ctx =>
            {
                ctx.Response.ContentType = "application/soap+xml; charset=utf-8";
                byte[] oversized = Encoding.UTF8.GetBytes(
                    "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><Big>" +
                    new string('X', 2048) +
                    "</Big></s:Body></s:Envelope>");
                await ctx.Response.Body.WriteAsync(oversized);
            },
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = clock,
                AuditCallback = audits.Add,
                ResponseProtection = new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap12ReplySignedBodyAndTimestampV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(serverCert),
                    Limits = new XmlSecurityLimits { MaxInputBytes = 1024 },
                    TimeProvider = clock,
                },
            });

        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Method = HttpMethods.Post;
        httpCtx.Request.Path = "/wssec";
        httpCtx.Request.ContentType = $"application/soap+xml; charset=utf-8; action=\"{WsSecTestNames.EchoAction}\"";
        httpCtx.Request.Body = new MemoryStream(protectedRequest);
        var respBody = new MemoryStream();
        httpCtx.Response.Body = respBody;

        await middleware.InvokeAsync(httpCtx);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, httpCtx.Response.StatusCode);
        string faultXml = Encoding.UTF8.GetString(respBody.ToArray());
        Assert.Contains("s:Fault", faultXml, StringComparison.Ordinal);
        Assert.DoesNotContain("XXXX", faultXml, StringComparison.Ordinal);
        Assert.Contains(audits, a => !a.Succeeded && string.Equals(a.Stage, "response-protection", StringComparison.Ordinal) && a.FailureKind == XmlSecurityFailureKind.LimitExceeded);
    }

    [Fact]
    public async Task ResponseProtection_DoesNotMisclassifyUnrelatedDownstreamMaxSizeExceeded()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var clientRsa = RSA.Create(2048);
        using var serverRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=m05b-client.invalid", now);
        using X509Certificate2 serverCert = CreateSelfSigned(serverRsa, "CN=m05b-server.invalid", now);

        byte[] plainRequest = BuildPlainSoap12(new Uri("https://example.invalid/wssec"), WsSecTestNames.EchoAction, "urn:uuid:m05b-req", "<Ping xmlns=\"urn:example:p\">ok</Ping>");
        byte[] protectedRequest = await WsSecuritySoapProtector.ProtectAsync(
            plainRequest,
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                TimeProvider = clock,
            });

        var audits = new List<SoapSecurityAuditEvent>();
        var middleware = new WsSecuritySoapMiddleware(
            _ => throw new XmlProcessingException("Unrelated downstream XML limit.", XmlProcessingFailureKind.MaxSizeExceeded),
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = clock,
                AuditCallback = audits.Add,
                ResponseProtection = new WsSecuritySoapProtectionOptions
                {
                    Profile = WsSecuritySoapProfile.Soap12ReplySignedBodyAndTimestampV1,
                    SigningCredentials = XmlSigningCredentials.FromCertificate(serverCert),
                    Limits = new XmlSecurityLimits { MaxInputBytes = 4096 },
                    TimeProvider = clock,
                },
            });

        var httpCtx = new DefaultHttpContext();
        httpCtx.Request.Method = HttpMethods.Post;
        httpCtx.Request.Path = "/wssec";
        httpCtx.Request.ContentType = $"application/soap+xml; charset=utf-8; action=\"{WsSecTestNames.EchoAction}\"";
        httpCtx.Request.Body = new MemoryStream(protectedRequest);
        httpCtx.Response.Body = new MemoryStream();

        XmlProcessingException propagated = await Assert.ThrowsAsync<XmlProcessingException>(() => middleware.InvokeAsync(httpCtx));
        Assert.Equal("Unrelated downstream XML limit.", propagated.Message);
        Assert.DoesNotContain(audits, a => string.Equals(a.Stage, "response-protection", StringComparison.Ordinal));
    }

    [Fact]
    public async Task P30_M06_SignedOnly_CreateDispatchEnvelope_StripsUntrustedEnvelopeXmlnsAndComments()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        using var clientRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=m06-client.invalid", now);

        byte[] plainRequest = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\" xmlns:ext=\"urn:trusted-or-unused\">" +
            "<env:Header>" +
            $"<a:Action env:mustUnderstand=\"1\">{WsSecTestNames.EchoAction}</a:Action>" +
            "<a:To env:mustUnderstand=\"1\">https://example.invalid/wssec</a:To>" +
            "<a:MessageID>urn:uuid:m06-msg</a:MessageID>" +
            "</env:Header>" +
            "<env:Body><Payload xmlns=\"urn:example:p\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">hello</Payload></env:Body>" +
            "</env:Envelope>");

        byte[] signed = await WsSecuritySoapProtector.ProtectAsync(
            plainRequest,
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                TimeProvider = clock,
            });

        // MITM mutates unsigned QName-only xmlns:ext on <env:Envelope> AND injects XML comments into signed <env:Body> and <a:Action>.
        string tampered = Encoding.UTF8.GetString(signed)
            .Replace("xmlns:ext=\"urn:trusted-or-unused\"", "xmlns:ext=\"urn:attacker-hijack\"", StringComparison.Ordinal)
            .Replace("hello</Payload>", "<!--smuggled-body-->hello</Payload>", StringComparison.Ordinal)
            .Replace($"{WsSecTestNames.EchoAction}</a:Action>", $"<!--smuggled-hdr-->{WsSecTestNames.EchoAction}</a:Action>", StringComparison.Ordinal);

        using ValidatedSoapEnvelope validated = await WsSecuritySoapProtector.ValidateAsync(
            Encoding.UTF8.GetBytes(tampered),
            new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = clock,
            });

        string stripped = Encoding.UTF8.GetString(validated.CreateDispatchEnvelopeUtf8(stripVerifiedSecurityHeader: true));
        Assert.DoesNotContain("urn:attacker-hijack", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns:ext", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-body", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-hdr", stripped, StringComparison.Ordinal);
        Assert.DoesNotContain("<!--", stripped, StringComparison.Ordinal);
        Assert.Contains("hello", stripped, StringComparison.Ordinal);

        string withSec = Encoding.UTF8.GetString(validated.CreateDispatchEnvelopeUtf8(stripVerifiedSecurityHeader: false));
        Assert.DoesNotContain("urn:attacker-hijack", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns:ext", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-body", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("smuggled-hdr", withSec, StringComparison.Ordinal);
        Assert.DoesNotContain("<!--", withSec, StringComparison.Ordinal);
        Assert.Contains("wsse:Security", withSec, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CombinedXuaAndWsSecurity_TamperedBodyUnderIntactSamlAssertion_IsRejectedBeforeDispatch()
    {
        DateTimeOffset now = XuaTestNames.HistoricalClock;
        var clock = new FixedClock(now);
        string fixtureDir = LocateXuaFixtureDirectory();
        using X509Certificate2 idpCert = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(Path.Combine(fixtureDir, "trusted.pem"), Encoding.UTF8));
        string intactAssertion = await File.ReadAllTextAsync(Path.Combine(fixtureDir, "intact.xml"), Encoding.UTF8);

        using var clientRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=xua-client.invalid", now);

        var xuaValidator = new XuaSamlAssertionValidator(new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([idpCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new AlwaysAcceptReplayCache(),
            TimeProvider = clock,
        });

        var recorder = new WsSecRecorder();
        var serverOptions = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
            XuaValidator = xuaValidator,
            RequireXuaAssertion = true,
        };

        var clientProtect = new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            TimeProvider = clock,
        };

        await using WebApplication app = await StartHostAsync(serverOptions, recorder);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var endpoint = new Uri(new Uri(app.Urls.Single()), "/generated");
        string bodyXml = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);

        // 1. Valid combined XUA SAML assertion + WS-Security body signature succeeds and exposes both contexts
        byte[] plainWithXua = BuildPlainSoap12(endpoint, WsSecTestNames.EchoAction, "urn:uuid:xua-ok-1", bodyXml, intactAssertion);
        byte[] signedCombined = await WsSecuritySoapProtector.ProtectAsync(plainWithXua, clientProtect);

        using HttpResponseMessage okResp = await SendSoap12BytesAsync(http, endpoint, WsSecTestNames.EchoAction, signedCombined);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        Assert.Equal(1, recorder.Calls);
        Assert.True(recorder.LastBodyWasProtected);
        Assert.False(string.IsNullOrEmpty(recorder.LastXuaAssertionId));

        // 2. Tamper <s:Body> under an INTACT signed SAML assertion -> MUST be rejected BEFORE dispatch!
        recorder.Reset();
        byte[] signedCombined2 = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(endpoint, WsSecTestNames.EchoAction, "urn:uuid:xua-tamper-2", bodyXml, intactAssertion),
            clientProtect);
        string tamperedStr = Encoding.UTF8.GetString(signedCombined2).Replace("extension=\"", "extension=\"TAMPERED-", StringComparison.Ordinal);
        Assert.NotEqual(Encoding.UTF8.GetString(signedCombined2), tamperedStr, StringComparer.Ordinal);

        using HttpResponseMessage tamperResp = await SendSoap12BytesAsync(http, endpoint, WsSecTestNames.EchoAction, Encoding.UTF8.GetBytes(tamperedStr));
        Assert.Equal(HttpStatusCode.Unauthorized, tamperResp.StatusCode);
        Assert.Equal(0, recorder.Calls);

        // 3. Intact signed SAML assertion ALONE (no WS-Security body signature) -> rejected BEFORE dispatch!
        recorder.Reset();
        byte[] assertionOnly = BuildPlainSoap12(endpoint, WsSecTestNames.EchoAction, "urn:uuid:xua-only-3", bodyXml, intactAssertion);
        using HttpResponseMessage onlyResp = await SendSoap12BytesAsync(http, endpoint, WsSecTestNames.EchoAction, assertionOnly);
        Assert.Equal(HttpStatusCode.BadRequest, onlyResp.StatusCode);
        Assert.Equal(0, recorder.Calls);
    }

    [Fact]
    public async Task NegativeMatrix_RejectsAllViolationsBeforeDispatch_WithSafeFaultsAndZeroProtectedCalls()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);

        using var clientRsa = RSA.Create(2048);
        using var rogueRsa = RSA.Create(2048);
        using var serverRsa = RSA.Create(2048);
        using var wrongRecipientRsa = RSA.Create(2048);
        using X509Certificate2 clientCert = CreateSelfSigned(clientRsa, "CN=trusted-client.invalid", now);
        using X509Certificate2 rogueCert = CreateSelfSigned(rogueRsa, "CN=rogue-client.invalid", now);
        using X509Certificate2 serverCert = CreateSelfSigned(serverRsa, "CN=trusted-server.invalid", now);
        using X509Certificate2 wrongRecipientCert = CreateSelfSigned(wrongRecipientRsa, "CN=wrong-server.invalid", now);

        var signedAudits = new ConcurrentQueue<SoapSecurityAuditEvent>();
        var encAudits = new ConcurrentQueue<SoapSecurityAuditEvent>();
        var signedRecorder = new WsSecRecorder();
        var encRecorder = new WsSecRecorder();

        var signedServerOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
            AllowedActions = [WsSecTestNames.EchoAction],
            AuditCallback = signedAudits.Enqueue,
        };

        var encServerOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(serverCert, "server-key"),
            ReplayCache = new BoundedMemoryReplayCache(64),
            TimeProvider = clock,
            AllowedActions = [WsSecTestNames.EchoAction],
            AuditCallback = encAudits.Enqueue,
        };

        await using WebApplication signedApp = await StartHostAsync(signedServerOpts, signedRecorder);
        await using WebApplication encApp = await StartHostAsync(encServerOpts, encRecorder);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });

        var signedEp = new Uri(new Uri(signedApp.Urls.Single()), "/generated");
        var encEp = new Uri(new Uri(encApp.Urls.Single()), "/generated");
        string bodyXml = System.Text.Xml.XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);

        var clientSignOpts = new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            TimeProvider = clock,
        };
        var clientEncOpts = new WsSecuritySoapProtectionOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
            SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
            EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(serverCert, "server-key"),
            TimeProvider = clock,
        };

        // 1. Missing required reference (sign without <a:To> covered using custom weak profile)
        var weakProfile = new WsSecuritySoapProfile("weak-no-to", WsSecurityProtectionMode.SignedOnly, requireToHeader: false);
        byte[] missingToRef = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-1", bodyXml, omitTo: true),
            new WsSecuritySoapProtectionOptions { Profile = weakProfile, SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert), TimeProvider = clock });
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, missingToRef, HttpStatusCode.BadRequest, signedRecorder);

        // 2. Duplicate wsu:Id
        byte[] validSigned = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-2", bodyXml),
            clientSignOpts);
        string validStr = Encoding.UTF8.GetString(validSigned);
        int idIdx = validStr.IndexOf("_stx_body_", StringComparison.Ordinal);
        string bodyId = validStr.Substring(idIdx, validStr.IndexOf('"', idIdx) - idIdx);
        string dupIdXml = validStr.Replace("</env:Header>", $"<x:Decoy xmlns:x=\"urn:decoy\" wsu:Id=\"{bodyId}\"/></env:Header>", StringComparison.Ordinal);
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, Encoding.UTF8.GetBytes(dupIdXml), HttpStatusCode.BadRequest, signedRecorder);

        // 3. Changed routing header (<a:To> altered after signing, AND HTTP Content-Type action smuggling)
        string alteredTo = validStr.Replace(signedEp.AbsoluteUri, "http://127.0.0.1/evil", StringComparison.Ordinal);
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, Encoding.UTF8.GetBytes(alteredTo), HttpStatusCode.Unauthorized, signedRecorder);
        await AssertRejectedAsync(http, signedEp, "urn:example:smuggled/Action", validSigned, HttpStatusCode.Unauthorized, signedRecorder);

        // 4. Stale/expired timestamp & future timestamp
        byte[] expiredMsg = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-exp", bodyXml),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                TimeProvider = new FixedClock(now.AddMinutes(-20)),
                TimestampLifetime = TimeSpan.FromMinutes(5),
            });
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, expiredMsg, HttpStatusCode.Unauthorized, signedRecorder);

        byte[] futureMsg = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-fut", bodyXml),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                TimeProvider = new FixedClock(now.AddMinutes(10)),
            });
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, futureMsg, HttpStatusCode.Unauthorized, signedRecorder);

        // 5. Untrusted signer token
        byte[] rogueMsg = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-rogue", bodyXml),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(rogueCert),
                TimeProvider = clock,
            });
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, rogueMsg, HttpStatusCode.Unauthorized, signedRecorder);

        // 6. Unexpected encryption sent to SignedOnly endpoint
        byte[] validEncForSigned = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-unexp-enc", bodyXml),
            clientEncOpts);
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, validEncForSigned, HttpStatusCode.BadRequest, signedRecorder);

        // 7. SOAP 1.1 rejected explicitly
        byte[] soap11 = Encoding.UTF8.GetBytes("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Header/><s:Body><Ping/></s:Body></s:Envelope>");
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, soap11, HttpStatusCode.BadRequest, signedRecorder);

        // 8. Missing mustUnderstand / unexpected s:role
        string noMu = validStr.Replace("env:mustUnderstand=\"1\"", "", StringComparison.Ordinal);
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, Encoding.UTF8.GetBytes(noMu), HttpStatusCode.BadRequest, signedRecorder);
        string badRole = validStr.Replace("env:mustUnderstand=\"1\"", "env:mustUnderstand=\"1\" env:role=\"http://www.w3.org/2003/05/soap-envelope/role/next\"", StringComparison.Ordinal);
        await AssertRejectedAsync(http, signedEp, WsSecTestNames.EchoAction, Encoding.UTF8.GetBytes(badRole), HttpStatusCode.BadRequest, signedRecorder);

        // 9. Plaintext downgrade sent to SignThenEncrypt endpoint
        byte[] signedOnlyToEnc = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(encEp, WsSecTestNames.EchoAction, "urn:uuid:neg-downgrade", bodyXml),
            clientSignOpts);
        await AssertRejectedAsync(http, encEp, WsSecTestNames.EchoAction, signedOnlyToEnc, HttpStatusCode.BadRequest, encRecorder);

        // 10. Wrong decryption recipient key
        byte[] wrongRecipMsg = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(encEp, WsSecTestNames.EchoAction, "urn:uuid:neg-wrong-recip", bodyXml),
            new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(clientCert),
                EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(wrongRecipientCert, "wrong-key"),
                TimeProvider = clock,
            });
        await AssertRejectedAsync(http, encEp, WsSecTestNames.EchoAction, wrongRecipMsg, HttpStatusCode.Unauthorized, encRecorder);

        // 11. Invalid AES-256-GCM authentication tag (1-bit tamper inside CipherValue of EncryptedData)
        byte[] validEnc = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(encEp, WsSecTestNames.EchoAction, "urn:uuid:neg-gcm-tag", bodyXml),
            clientEncOpts);
        byte[] tamperedTag = FlipLastCipherValueBit(validEnc);
        await AssertRejectedAsync(http, encEp, WsSecTestNames.EchoAction, tamperedTag, HttpStatusCode.Unauthorized, encRecorder);

        // 12. Unsupported protection order: Encrypt-Then-Sign (encrypt Body FIRST, then sign the encrypted Body) -> rejected!
        byte[] plainForOrder = BuildPlainSoap12(encEp, WsSecTestNames.EchoAction, "urn:uuid:neg-order", bodyXml);
        byte[] encryptedFirst = XmlEncryption.Encrypt(
            plainForOrder,
            XmlTargetSelector.ForElement(new XmlExpandedName("Body", WsSecTestNames.Soap12Ns), [new XmlExpandedName("Envelope", WsSecTestNames.Soap12Ns)]),
            XmlEncryptionMode.Content,
            XmlEncryptionRecipient.FromCertificate(serverCert, "server-key"));
        // Sign the already-encrypted body (bypassing ProtectAsync's guard by using XmlStreamingSignature directly)
        byte[] encryptThenSign = await BuildEncryptThenSignEnvelopeAsync(encryptedFirst, clientCert, now);
        await AssertRejectedAsync(http, encEp, WsSecTestNames.EchoAction, encryptThenSign, HttpStatusCode.Unauthorized, encRecorder);

        // 13. Concurrent 8-way replay attack: exactly 1 dispatch, 7 rejected with 401!
        signedRecorder.Reset();
        byte[] replayMsg = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-replay-race", bodyXml),
            clientSignOpts);
        Task<HttpResponseMessage>[] race = Enumerable.Range(0, 8)
            .Select(_ => SendSoap12BytesAsync(http, signedEp, WsSecTestNames.EchoAction, replayMsg))
            .ToArray();
        HttpResponseMessage[] results = await Task.WhenAll(race);
        try
        {
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.Equal(7, results.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
            Assert.Equal(1, signedRecorder.Calls);
        }
        finally
        {
            foreach (HttpResponseMessage r in results) r.Dispose();
        }

        // Verify all audits are privacy-safe (no raw MessageID URNs leaked!)
        Assert.All(signedAudits.Concat(encAudits), a =>
        {
            if (a.ReplayKeyHashSha256 is not null)
                Assert.DoesNotContain("urn:uuid:", a.ReplayKeyHashSha256, StringComparison.Ordinal);
        });

        // 14. HTTP Content-Type smuggling: duplicate action, explicit empty action="", and malformed Content-Type fail closed
        byte[] ctSmugMsg = await WsSecuritySoapProtector.ProtectAsync(
            BuildPlainSoap12(signedEp, WsSecTestNames.EchoAction, "urn:uuid:neg-ct-smug", bodyXml),
            clientSignOpts);
        foreach (string badCt in new[]
        {
            $"application/soap+xml; charset=utf-8; action=\"{WsSecTestNames.EchoAction}\"; action=\"urn:evil\"",
            "application/soap+xml; charset=utf-8; action=\"\"",
            "not/a/valid/media;type;=",
        })
        {
            signedRecorder.Reset();
            using var req = new HttpRequestMessage(HttpMethod.Post, signedEp) { Content = new ByteArrayContent(ctSmugMsg) };
            req.Content.Headers.TryAddWithoutValidation("Content-Type", badCt);
            using HttpResponseMessage badCtResp = await http.SendAsync(req);
            Assert.True(badCtResp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest, $"Expected 400/401 for '{badCt}', got {badCtResp.StatusCode}");
            Assert.Equal(0, signedRecorder.Calls);
        }

        // 15. Exact MaxAttributesPerElement enforcement in InspectSoapEnvelope (STX_SEC_LIMIT_ATTRIBUTES)
        var tightAttrOpts = new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: false),
            ReplayCache = new BoundedMemoryReplayCache(8),
            TimeProvider = clock,
            Limits = new XmlSecurityLimits { MaxAttributesPerElement = 2 },
        };
        byte[] threeAttrEnv = Encoding.UTF8.GetBytes(
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" a=\"1\" b=\"2\"><s:Header/><s:Body/></s:Envelope>");
        XmlSecurityException attrEx = await Assert.ThrowsAsync<XmlSecurityException>(async () =>
            await WsSecuritySoapProtector.ValidateAsync(threeAttrEnv, tightAttrOpts));
        Assert.Equal("STX_SEC_LIMIT_ATTRIBUTES", attrEx.FailureCode);

        // 16. Non-colliding WSU prefix selection when <s:Envelope> already binds xmlns:wsu to a different namespace
        byte[] collidingWsuEnv = Encoding.UTF8.GetBytes(
            "<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\" xmlns:wsu=\"urn:other:non-wsse\">" +
            $"<env:Header><a:Action env:mustUnderstand=\"1\">{WsSecTestNames.EchoAction}</a:Action>" +
            $"<a:To env:mustUnderstand=\"1\">{signedEp.AbsoluteUri}</a:To>" +
            "<a:MessageID>urn:uuid:neg-wsu-collision</a:MessageID></env:Header>" +
            "<env:Body><Ping xmlns=\"urn:example:p\">ok</Ping></env:Body></env:Envelope>");
        byte[] protectedColliding = await WsSecuritySoapProtector.ProtectAsync(collidingWsuEnv, clientSignOpts);
        Assert.Contains("xmlns:stxwsu=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"", Encoding.UTF8.GetString(protectedColliding), StringComparison.Ordinal);
        using ValidatedSoapEnvelope validatedColliding = await WsSecuritySoapProtector.ValidateAsync(protectedColliding, new WsSecuritySoapValidationOptions
        {
            Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([clientCert], enforceValidityWindow: true, timeProvider: clock),
            ReplayCache = new BoundedMemoryReplayCache(8),
            TimeProvider = clock,
        });
        Assert.Equal("urn:uuid:neg-wsu-collision", validatedColliding.Context.VerifiedMessageId);

        // 17. Utf8Canonicalizer with XmlTargetSelector.ForElement(...) works for unique match and fails closed on ambiguous duplicate
        XmlTargetSelector bodyElemSel = XmlTargetSelector.ForElement(
            new XmlExpandedName("Body", WsSecTestNames.Soap12Ns),
            [new XmlExpandedName("Envelope", WsSecTestNames.Soap12Ns)]);
        byte[] canonBody = Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes("<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><X>1</X></s:Body></s:Envelope>"),
            new XmlCanonicalizationOptions { TargetSelector = bodyElemSel });
        Assert.Equal("<s:Body xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><X>1</X></s:Body>", Encoding.UTF8.GetString(canonBody));

        XmlSecurityException dupBodyCanonEx = Assert.Throws<XmlSecurityException>(() => Utf8Canonicalizer.CanonicalizeToUtf8Bytes(
            Encoding.UTF8.GetBytes("<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body/><s:Body/></s:Envelope>"),
            new XmlCanonicalizationOptions { TargetSelector = bodyElemSel }));
        Assert.Equal(XmlSecurityFailureKind.AmbiguousTarget, dupBodyCanonEx.FailureKind);
    }

    [Fact]
    public async Task IndependentPeerInterop_PythonSignXmlAndCryptography_Bidirectional()
    {
        const string pythonExe = "/tmp/stx-p16-venv/bin/python";
        if (!File.Exists(pythonExe))
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var clock = new FixedClock(now);
        string pyCreated = now.AddSeconds(-30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        string pyExpires = now.AddMinutes(5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        using var stxRsa = RSA.Create(2048);
        using var peerRsa = RSA.Create(2048);
        using X509Certificate2 stxCert = CreateSelfSigned(stxRsa, "CN=stx-peer.invalid", now);
        using X509Certificate2 peerCert = CreateSelfSigned(peerRsa, "CN=py-peer.invalid", now);

        string tempDir = Path.Combine(Path.GetTempPath(), "stx-wssec-interop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string stxCertPem = Path.Combine(tempDir, "stx-cert.pem");
            string stxKeyPem = Path.Combine(tempDir, "stx-key.pem");
            string peerCertPem = Path.Combine(tempDir, "peer-cert.pem");
            string peerKeyPem = Path.Combine(tempDir, "peer-key.pem");
            await File.WriteAllTextAsync(stxCertPem, stxCert.ExportCertificatePem(), Encoding.ASCII);
            await File.WriteAllTextAsync(stxKeyPem, stxRsa.ExportPkcs8PrivateKeyPem(), Encoding.ASCII);
            await File.WriteAllTextAsync(peerCertPem, peerCert.ExportCertificatePem(), Encoding.ASCII);
            await File.WriteAllTextAsync(peerKeyPem, peerRsa.ExportPkcs8PrivateKeyPem(), Encoding.ASCII);

            // Direction 1: STX -> Python independent verification (SignedOnly + SignThenEncrypt)
            var endpoint = new Uri("https://peer.example.invalid/wssec");
            string payloadXml = "<Order xmlns=\"urn:example:order\"><OrderId>ORD-688-99</OrderId><Amount>42.50</Amount></Order>";
            byte[] plainEnv = BuildPlainSoap12(endpoint, WsSecTestNames.EchoAction, "urn:uuid:stx-to-py-1", payloadXml);

            byte[] stxSignedOnly = await WsSecuritySoapProtector.ProtectAsync(plainEnv, new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(stxCert),
                TimeProvider = clock,
            });
            byte[] stxSignThenEncrypt = await WsSecuritySoapProtector.ProtectAsync(plainEnv, new WsSecuritySoapProtectionOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
                SigningCredentials = XmlSigningCredentials.FromCertificate(stxCert),
                EncryptionRecipient = XmlEncryptionRecipient.FromCertificate(peerCert, "py-peer-key"),
                TimeProvider = clock,
            });

            string stxSignedPath = Path.Combine(tempDir, "stx-signed.xml");
            string stxEncPath = Path.Combine(tempDir, "stx-enc.xml");
            string pySignedOutPath = Path.Combine(tempDir, "py-signed.xml");
            string pyEncOutPath = Path.Combine(tempDir, "py-enc.xml");
            await File.WriteAllBytesAsync(stxSignedPath, stxSignedOnly);
            await File.WriteAllBytesAsync(stxEncPath, stxSignThenEncrypt);

            string scriptPath = Path.Combine(tempDir, "interop.py");
            await File.WriteAllTextAsync(scriptPath, """
import base64, os, sys
from lxml import etree
from signxml import XMLSigner, XMLVerifier, methods
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding
from cryptography.hazmat.primitives.ciphers.aead import AESGCM

stx_cert_pem = open(sys.argv[1], "rb").read()
stx_key = serialization.load_pem_private_key(open(sys.argv[2], "rb").read(), password=None)
peer_cert_pem = open(sys.argv[3], "rb").read()
peer_key = serialization.load_pem_private_key(open(sys.argv[4], "rb").read(), password=None)
stx_signed_path, stx_enc_path, py_signed_out, py_enc_out = sys.argv[5:9]

NS = {
    "s": "http://www.w3.org/2003/05/soap-envelope",
    "a": "http://www.w3.org/2005/08/addressing",
    "wsse": "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd",
    "wsu": "http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd",
    "ds": "http://www.w3.org/2000/09/xmldsig#",
    "xenc": "http://www.w3.org/2001/04/xmlenc#",
}

def verify_wssec_sig(xml_bytes, cert_pem):
    root = etree.fromstring(xml_bytes)
    def resolve_wsu(uri):
        assert uri.startswith("#")
        matches = root.xpath(f"//*[@wsu:Id='{uri[1:]}']", namespaces=NS)
        assert len(matches) == 1, f"Expected 1 match for {uri}, got {len(matches)}"
        return matches[0]
    res = XMLVerifier().verify(root, x509_cert=cert_pem, expect_references=5, uri_resolver=resolve_wsu)
    assert len(res) == 5, f"Expected 5 verified refs, got {len(res)}"

# 1a. Verify STX SignedOnly
verify_wssec_sig(open(stx_signed_path, "rb").read(), stx_cert_pem)

# 1b. Decrypt STX SignThenEncrypt using independent cryptography AES-256-GCM + RSA-OAEP-SHA256, then verify XMLDSig!
enc_root = etree.fromstring(open(stx_enc_path, "rb").read())
body = enc_root.find("s:Body", NS)
ed = body.find("xenc:EncryptedData", NS)
assert ed is not None and ed.get("Type") == "http://www.w3.org/2001/04/xmlenc#Content"
ek_cv = base64.b64decode(ed.find("ds:KeyInfo/xenc:EncryptedKey/xenc:CipherData/xenc:CipherValue", NS).text.strip())
cek = peer_key.decrypt(ek_cv, padding.OAEP(mgf=padding.MGF1(algorithm=hashes.SHA256()), algorithm=hashes.SHA256(), label=None))
ed_cv = base64.b64decode(ed.find("xenc:CipherData/xenc:CipherValue", NS).text.strip())
plain_content = AESGCM(cek).decrypt(ed_cv[:12], ed_cv[12:], None)
assert b"ORD-688-99" in plain_content
# Splice decrypted content back into <s:Body> using exact byte replacement and verify STX XMLDSig!
enc_raw = open(stx_enc_path, "rb").read()
ed_start = enc_raw.index(b"<xenc:EncryptedData")
ed_end = enc_raw.index(b"</xenc:EncryptedData>") + len(b"</xenc:EncryptedData>")
reconstructed = enc_raw[:ed_start] + plain_content + enc_raw[ed_end:]
verify_wssec_sig(reconstructed, stx_cert_pem)

# 2a. Build & sign SOAP 1.2 envelope independently in Python (NO wsu:Id on <wsse:Security>!)
base_xml = f'''<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:a="http://www.w3.org/2005/08/addressing" xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd"><s:Header><a:Action wsu:Id="py_act_1" s:mustUnderstand="1">urn:example:wssec:service/Echo</a:Action><a:To wsu:Id="py_to_1" s:mustUnderstand="1">https://stx.example.invalid/wssec</a:To><a:MessageID wsu:Id="py_mid_1">urn:uuid:py-to-stx-1</a:MessageID><wsse:Security s:mustUnderstand="1"><wsu:Timestamp wsu:Id="py_ts_1"><wsu:Created>{sys.argv[9]}</wsu:Created><wsu:Expires>{sys.argv[10]}</wsu:Expires></wsu:Timestamp></wsse:Security></s:Header><s:Body wsu:Id="py_body_1"><Order xmlns="urn:example:order"><OrderId>PY-688-77</OrderId></Order></s:Body></s:Envelope>'''.encode("utf-8")

root2 = etree.fromstring(base_xml)
signer = XMLSigner(
    method=methods.detached,
    signature_algorithm="rsa-sha256",
    digest_algorithm="sha256",
    c14n_algorithm="http://www.w3.org/2001/10/xml-exc-c14n#",
)
# Register wsu:Id lookup on signxml signer by setting id_attribute to Clark-free lookup via uri_resolver?
# signxml XMLSigner resolves reference_uri via XMLProcessor._resolve_reference using id_attribute; use wsu:Id via custom resolver
class WsuSigner(XMLSigner):
    def _resolve_reference(self, doc_root, reference, uri_resolver=None):
        uri = reference.get("URI")
        if uri and uri.startswith("#"):
            matches = doc_root.xpath(f"//*[@wsu:Id='{uri[1:]}']", namespaces=NS)
            assert len(matches) == 1
            return matches[0]
        return super()._resolve_reference(doc_root, reference, uri_resolver=uri_resolver)

sig_elem = WsuSigner(
    method=methods.detached,
    signature_algorithm="rsa-sha256",
    digest_algorithm="sha256",
    c14n_algorithm="http://www.w3.org/2001/10/xml-exc-c14n#",
).sign(
    root2,
    key=peer_key,
    cert=peer_cert_pem,
    reference_uri=["#py_ts_1", "#py_body_1", "#py_act_1", "#py_to_1", "#py_mid_1"],
)
root2.find("s:Header/wsse:Security", NS).append(sig_elem)
py_signed_bytes = etree.tostring(root2)
open(py_signed_out, "wb").write(py_signed_bytes)

# 2b. Sign-Then-Encrypt independently in Python targeting STX recipient cert
stx_pub = stx_key.public_key()
cek2 = os.urandom(32)
iv2 = os.urandom(12)
body_inner = b'<Order xmlns="urn:example:order"><OrderId>PY-688-77</OrderId></Order>'
ct2 = iv2 + AESGCM(cek2).encrypt(iv2, body_inner, None)
wrapped2 = stx_pub.encrypt(cek2, padding.OAEP(mgf=padding.MGF1(algorithm=hashes.SHA256()), algorithm=hashes.SHA256(), label=None))
ed_xml = (
    '<xenc:EncryptedData xmlns:xenc="http://www.w3.org/2001/04/xmlenc#" Id="py_enc_1" Type="http://www.w3.org/2001/04/xmlenc#Content">'
    '<xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#aes256-gcm"/>'
    '<ds:KeyInfo xmlns:ds="http://www.w3.org/2000/09/xmldsig#">'
    '<xenc:EncryptedKey><xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#rsa-oaep">'
    '<ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>'
    '<xenc11:MGF xmlns:xenc11="http://www.w3.org/2009/xmlenc11#" Algorithm="http://www.w3.org/2009/xmlenc11#mgf1sha256"/>'
    '</xenc:EncryptionMethod><xenc:CipherData><xenc:CipherValue>' + base64.b64encode(wrapped2).decode() + '</xenc:CipherValue></xenc:CipherData>'
    '</xenc:EncryptedKey></ds:KeyInfo>'
    '<xenc:CipherData><xenc:CipherValue>' + base64.b64encode(ct2).decode() + '</xenc:CipherValue></xenc:CipherData>'
    '</xenc:EncryptedData>'
).encode("utf-8")
py_enc_bytes = py_signed_bytes.replace(body_inner, ed_xml, 1)
assert py_enc_bytes != py_signed_bytes
open(py_enc_out, "wb").write(py_enc_bytes)
print("PY_INTEROP_OK")
""", Encoding.UTF8);

            var psi = new ProcessStartInfo(pythonExe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(scriptPath);
            psi.ArgumentList.Add(stxCertPem);
            psi.ArgumentList.Add(stxKeyPem);
            psi.ArgumentList.Add(peerCertPem);
            psi.ArgumentList.Add(peerKeyPem);
            psi.ArgumentList.Add(stxSignedPath);
            psi.ArgumentList.Add(stxEncPath);
            psi.ArgumentList.Add(pySignedOutPath);
            psi.ArgumentList.Add(pyEncOutPath);
            psi.ArgumentList.Add(pyCreated);
            psi.ArgumentList.Add(pyExpires);

            using Process proc = Process.Start(psi)!;
            string stdout = await proc.StandardOutput.ReadToEndAsync();
            string stderr = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            Assert.True(proc.ExitCode == 0, $"Python interop failed ({proc.ExitCode}): {stderr}\n{stdout}");
            Assert.Contains("PY_INTEROP_OK", stdout, StringComparison.Ordinal);

            // Direction 2: STX verifies Python-produced SignedOnly and SignThenEncrypt envelopes!
            byte[] pySigned = await File.ReadAllBytesAsync(pySignedOutPath);
            byte[] pyEnc = await File.ReadAllBytesAsync(pyEncOutPath);
            string peerThumb = Convert.ToHexString(SHA256.HashData(peerCert.RawDataMemory.Span));

            using ValidatedSoapEnvelope valPySigned = await WsSecuritySoapProtector.ValidateAsync(pySigned, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([peerCert], enforceValidityWindow: true, timeProvider: clock),
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = clock,
            });
            Assert.Equal(peerThumb, valPySigned.Context.Signer.ThumbprintSha256);
            Assert.Equal(WsSecTestNames.EchoAction, valPySigned.Context.VerifiedAction);
            Assert.Equal("https://stx.example.invalid/wssec", valPySigned.Context.VerifiedTo);
            Assert.Equal("urn:uuid:py-to-stx-1", valPySigned.Context.VerifiedMessageId);
            Assert.Contains("PY-688-77", Encoding.UTF8.GetString(valPySigned.VerifiedBodyUtf8.Span), StringComparison.Ordinal);

            using ValidatedSoapEnvelope valPyEnc = await WsSecuritySoapProtector.ValidateAsync(pyEnc, new WsSecuritySoapValidationOptions
            {
                Profile = WsSecuritySoapProfile.Soap12SignedAndEncryptedBodyV1,
                SignerTrustPolicy = new PinnedCertificateTrustPolicy([peerCert], enforceValidityWindow: true, timeProvider: clock),
                DecryptionKeyResolver = StaticRsaDecryptionKeyResolver.FromCertificate(stxCert, "stx-key"),
                ReplayCache = new BoundedMemoryReplayCache(16),
                TimeProvider = clock,
            });
            Assert.Equal(peerThumb, valPyEnc.Context.Signer.ThumbprintSha256);
            Assert.True(valPyEnc.Context.WasEncrypted);
            Assert.Contains("PY-688-77", Encoding.UTF8.GetString(valPyEnc.VerifiedBodyUtf8.Span), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task<byte[]> BuildEncryptThenSignEnvelopeAsync(byte[] encryptedBodyEnvelope, X509Certificate2 signerCert, DateTimeOffset now)
    {
        string xml = Encoding.UTF8.GetString(encryptedBodyEnvelope);
        string tsXml =
            $"<wsse:Security xmlns:wsse=\"{WsSecTestNames.WsseNs}\" env:mustUnderstand=\"1\">" +
            $"<wsu:Timestamp wsu:Id=\"ets_ts\"><wsu:Created>{now:yyyy-MM-dd'T'HH:mm:ss'Z'}</wsu:Created><wsu:Expires>{now.AddMinutes(5):yyyy-MM-dd'T'HH:mm:ss'Z'}</wsu:Expires></wsu:Timestamp>" +
            "</wsse:Security>";
        xml = xml.Replace("<env:Envelope ", $"<env:Envelope xmlns:wsu=\"{WsSecTestNames.WsuNs}\" ", StringComparison.Ordinal)
                 .Replace("<env:Body>", "<env:Body wsu:Id=\"ets_body\">", StringComparison.Ordinal)
                 .Replace("<a:Action ", "<a:Action wsu:Id=\"ets_act\" ", StringComparison.Ordinal)
                 .Replace("<a:To ", "<a:To wsu:Id=\"ets_to\" ", StringComparison.Ordinal)
                 .Replace("<a:MessageID>", "<a:MessageID wsu:Id=\"ets_mid\">", StringComparison.Ordinal)
                 .Replace("</env:Header>", tsXml + "</env:Header>", StringComparison.Ordinal);

        var envName = new XmlExpandedName("Envelope", WsSecTestNames.Soap12Ns);
        var hdrName = new XmlExpandedName("Header", WsSecTestNames.Soap12Ns);
        var secName = new XmlExpandedName("Security", WsSecTestNames.WsseNs);
        XmlTargetSelector[] targets =
        [
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Timestamp", WsSecTestNames.WsuNs), XmlIdAttributeRule.WsuId, [envName, hdrName, secName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Body", WsSecTestNames.Soap12Ns), XmlIdAttributeRule.WsuId, [envName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("Action", WsSecTestNames.WsaNs), XmlIdAttributeRule.WsuId, [envName, hdrName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("To", WsSecTestNames.WsaNs), XmlIdAttributeRule.WsuId, [envName, hdrName]),
            XmlTargetSelector.ForIdentifiedElement(new XmlExpandedName("MessageID", WsSecTestNames.WsaNs), XmlIdAttributeRule.WsuId, [envName, hdrName]),
        ];

        return await XmlStreamingSignature.SignMultiReferenceAsync(
            Encoding.UTF8.GetBytes(xml),
            targets,
            XmlTargetSelector.ForElement(secName, [envName, hdrName]),
            XmlSigningCredentials.FromCertificate(signerCert),
            options: new XmlSigningOptions { Profile = WsSecuritySoapProfile.WsSecuritySignatureRsaSha256V1 });
    }

    private static byte[] FlipLastCipherValueBit(byte[] encryptedXml)
    {
        string s = Encoding.UTF8.GetString(encryptedXml);
        int lastStart = s.LastIndexOf("<xenc:CipherValue>", StringComparison.Ordinal);
        Assert.True(lastStart >= 0);
        int contentStart = lastStart + "<xenc:CipherValue>".Length;
        int contentEnd = s.IndexOf("</xenc:CipherValue>", contentStart, StringComparison.Ordinal);
        byte[] raw = Convert.FromBase64String(s[contentStart..contentEnd]);
        raw[^1] ^= 0x01;
        string tampered = s[..contentStart] + Convert.ToBase64String(raw) + s[contentEnd..];
        return Encoding.UTF8.GetBytes(tampered);
    }

    private static async Task AssertRejectedAsync(
        HttpClient http,
        Uri endpoint,
        string action,
        byte[] payload,
        HttpStatusCode expectedStatus,
        WsSecRecorder recorder)
    {
        recorder.Reset();
        using HttpResponseMessage resp = await SendSoap12BytesAsync(http, endpoint, action, payload);
        Assert.Equal(expectedStatus, resp.StatusCode);
        Assert.Equal(0, recorder.Calls);
        string body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("s:Fault", body, StringComparison.Ordinal);
    }

    private static async Task<WebApplication> StartHostAsync(WsSecuritySoapValidationOptions options, WsSecRecorder recorder)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, 0);
            o.Limits.MaxRequestBodySize = options.Limits.MaxInputBytes;
        });
        builder.Services.AddSingleton(recorder);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<WsSecDispatchService>();
        builder.Services.AddServiceModelServices();

        WebApplication app = builder.Build();
        app.UseSystemTextXmlWsSecurity(options);
        ((IApplicationBuilder)app).UseServiceModel(services =>
        {
            var binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = options.Limits.MaxInputBytes });
            services.AddService<WsSecDispatchService>();
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecStockService>(binding, "/stock");
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecReflectionService>(binding, "/reflection");
            services.AddServiceEndpoint<WsSecDispatchService, IWsSecGeneratedService>(binding, "/generated");
        });

        await app.StartAsync();
        return app;
    }

    private static byte[] BuildPlainSoap12(Uri endpoint, string action, string msgId, string bodyXml, string? assertionXml = null, bool omitTo = false)
    {
        string toHdr = omitTo ? "" : $"<a:To env:mustUnderstand=\"1\">{endpoint.AbsoluteUri}</a:To>";
        string secHdr = assertionXml is not null
            ? $"<wsse:Security xmlns:wsse=\"{WsSecTestNames.WsseNs}\" env:mustUnderstand=\"1\">{assertionXml}</wsse:Security>"
            : "";
        return Encoding.UTF8.GetBytes(
            $"<env:Envelope xmlns:env=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            $"<env:Header>" +
            $"<a:Action env:mustUnderstand=\"1\">{action}</a:Action>" +
            toHdr +
            $"<a:MessageID>{msgId}</a:MessageID>" +
            $"<a:ReplyTo><a:Address>http://www.w3.org/2005/08/addressing/anonymous</a:Address></a:ReplyTo>" +
            secHdr +
            $"</env:Header>" +
            $"<env:Body>{bodyXml}</env:Body>" +
            $"</env:Envelope>");
    }

    private static async Task<HttpResponseMessage> SendSoap12BytesAsync(HttpClient client, Uri endpoint, string action, byte[] bodyBytes)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new ByteArrayContent(bodyBytes),
        };
        var ct = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        ct.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        req.Content.Headers.ContentType = ct;
        return await client.SendAsync(req);
    }

    private static X509Certificate2 CreateSelfSigned(RSA rsa, string subject, DateTimeOffset now)
    {
        var req = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        return req.CreateSelfSigned(now.AddDays(-1), now.AddDays(30));
    }

    private static string LocateXuaFixtureDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "tools", "XuaVerification", "fixtures");
            if (Directory.Exists(candidate))
                return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate tools/XuaVerification/fixtures.");
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class AlwaysAcceptReplayCache : IXmlReplayCache
    {
        public XmlReplayCheckResult CheckAndRecord(string replayKey, DateTimeOffset expiresAtUtc, DateTimeOffset nowUtc) => XmlReplayCheckResult.Accepted;
    }
}
