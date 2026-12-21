using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.CoreWCF.Security;
using System.Text.Xml.Cryptography;
using System.Text.Xml.Healthcare.Contracts.Atna;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using CoreWCF;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.CoreWCF.Security.Tests;

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti55SoapReq
{
    [MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader? Security { get; set; }

    [MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest Request { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti55SoapResp
{
    [MessageBodyMember(Name = "PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryResponse Response { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti38SoapReq
{
    [MessageBodyMember(Name = "AdhocQueryRequest", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryRequest Request { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti38SoapResp
{
    [MessageBodyMember(Name = "AdhocQueryResponse", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryResponse Response { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti39SoapReq
{
    [MessageBodyMember(Name = "RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetRequest Request { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti39SoapResp
{
    [MessageBodyMember(Name = "RetrieveDocumentSetResponse", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetResponse Response { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti80SoapReq
{
    [MessageBodyMember(Name = "ProvideAndRegisterDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti80ProvideAndRegisterDocumentSetRequest Request { get; set; } = null!;
}

[MessageContract(IsWrapped = false)]
public sealed class AtnaIti80SoapResp
{
    [MessageBodyMember(Name = "RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
    public EbXmlRegistryResponse Response { get; set; } = null!;
}

[ServiceContract(Namespace = TefcaNamespaces.XdsB), XmlSerializerFormat]
public interface IAtnaCoreWcfGatewayService
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    AtnaIti55SoapResp Iti55(AtnaIti55SoapReq request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    AtnaIti38SoapResp Iti38(AtnaIti38SoapReq request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    AtnaIti39SoapResp Iti39(AtnaIti39SoapReq request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    AtnaIti80SoapResp Iti80(AtnaIti80SoapReq request);
}

public sealed class AtnaLoopbackArrReceiver
{
    private readonly ConcurrentQueue<byte[]> _frames = new();

    public void Accept(AtnaAuditMessage message)
    {
        var writer = new ArrayBufferWriter<byte>(2048);
        AtnaSyslogFraming.WriteOctetCountedFrame(writer, message);
        _frames.Enqueue(writer.WrittenSpan.ToArray());
    }

    public List<AtnaAuditMessage> DrainDecoded()
    {
        var decoded = new List<AtnaAuditMessage>();
        while (_frames.TryDequeue(out byte[]? raw))
        {
            var seq = new ReadOnlySequence<byte>(raw);
            Assert.True(AtnaSyslogFraming.TryReadOctetCountedFrame(ref seq, out AtnaParsedSyslogFrame frame));
            Assert.True(seq.IsEmpty);
            Assert.True(frame.HasUtf8Bom);
            Assert.Equal(AtnaNamespaces.Rfc5424MsgId, frame.MsgId);
            AtnaAuditMessage? msg = StxSerializer.Deserialize<AtnaAuditMessage>(frame.XmlPayload.Span, AtnaXmlContext.Default);
            Assert.NotNull(msg);
            decoded.Add(msg!);
        }
        return decoded;
    }
}

public sealed class AtnaCoreWcfGatewayService(AtnaLoopbackArrReceiver arr) : IAtnaCoreWcfGatewayService
{
    public AtnaIti55SoapResp Iti55(AtnaIti55SoapReq request)
    {
        byte[] query = StxSerializer.SerializeToUtf8Bytes(request.Request, TefcaXmlContext.Default);
        arr.Accept(AtnaSyntheticFixtures.CreateIti55Audit(AtnaGatewayRole.RespondingGateway, xuaAssertion: request.Security?.Assertion, queryPayloadUtf8: query));
        return new AtnaIti55SoapResp { Response = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1) };
    }

    public AtnaIti38SoapResp Iti38(AtnaIti38SoapReq request)
    {
        byte[] query = StxSerializer.SerializeToUtf8Bytes(request.Request, TefcaXmlContext.Default);
        arr.Accept(AtnaSyntheticFixtures.CreateIti38Audit(AtnaGatewayRole.RespondingGateway, queryPayloadUtf8: query));
        return new AtnaIti38SoapResp { Response = TefcaSyntheticFixtures.CreateIti38Response(entryCount: 2) };
    }

    public AtnaIti39SoapResp Iti39(AtnaIti39SoapReq request)
    {
        int count = Math.Max(1, request.Request.DocumentRequests?.Count ?? 1);
        arr.Accept(AtnaSyntheticFixtures.CreateIti39Audit(AtnaGatewayRole.RespondingGateway, documentCount: count));
        return new AtnaIti39SoapResp { Response = TefcaSyntheticFixtures.CreateIti39Response(payloadSizeBytes: 1024, documentCount: count) };
    }

    public AtnaIti80SoapResp Iti80(AtnaIti80SoapReq request)
    {
        arr.Accept(AtnaSyntheticFixtures.CreateIti80Audit(AtnaGatewayRole.RespondingGateway));
        return new AtnaIti80SoapResp { Response = TefcaSyntheticFixtures.CreateSuccessRegistryResponse() };
    }
}

public sealed class AtnaCoreWcfAuditTests
{
    private static readonly string FixtureDir = LocateXuaFixtureDirectory();

    [Fact]
    public async Task CoreWcf_Soap12_ITI55_38_39_80_and_Xua_failures_emit_framed_ATNA_records()
    {
        using X509Certificate2 trustedCert = X509Certificate2.CreateFromPem(
            File.ReadAllText(Path.Combine(FixtureDir, "trusted.pem")));
        var clock = new FixedTimeProvider(XuaTestNames.HistoricalClock);
        var arr = new AtnaLoopbackArrReceiver();

        var xuaOptions = new XuaSamlValidationOptions
        {
            SignerTrustPolicy = new PinnedCertificateTrustPolicy([trustedCert], enforceValidityWindow: true, timeProvider: clock),
            ValidIssuers = [XuaTestNames.Issuer],
            ValidAudiences = [XuaTestNames.Audience],
            ReplayCache = new BoundedMemoryReplayCache(maxEntries: 64),
            TimeProvider = clock,
            AuditCallback = ev =>
            {
                if (!ev.Succeeded)
                {
                    arr.Accept(AtnaSyntheticFixtures.CreateSecurityAlertAudit(new AtnaSecurityAlertInput(
                        ev.Stage,
                        ev.FailureKind?.ToString() ?? "AuthenticationFailed",
                        ev.FailureCode,
                        ev.EndpointPath,
                        ev.ReplayKeyHashSha256,
                        ev.SignerThumbprintSha256,
                        ev.TimestampUtc)));
                }
            },
        };

        await using WebApplication app = await StartGatewayHostAsync(xuaOptions, arr);
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        var endpoint = new Uri(new Uri(app.Urls.Single()), "/ihe/gateway");
        string intactAssertion = File.ReadAllText(Path.Combine(FixtureDir, "intact.xml"), new UTF8Encoding(false, true));

        // 1. Happy path + replay + negative XUA cases on secured ITI-55 endpoint.
        string iti55Body = StxSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), TefcaXmlContext.Default);
        using (HttpResponseMessage ok = await SendSoap12Async(client, endpoint, TefcaNamespaces.Iti55Action, BuildEnvelope(endpoint, TefcaNamespaces.Iti55Action, iti55Body, intactAssertion)))
        {
            Assert.True(ok.StatusCode == HttpStatusCode.OK, $"{ok.StatusCode}: {await ok.Content.ReadAsStringAsync()}");
        }

        // Replay of the exact same intact assertion -> rejected + DCM 110113 alert
        using (HttpResponseMessage replay = await SendSoap12Async(client, endpoint, TefcaNamespaces.Iti55Action, BuildEnvelope(endpoint, TefcaNamespaces.Iti55Action, iti55Body, intactAssertion)))
        {
            Assert.NotEqual(HttpStatusCode.OK, replay.StatusCode);
        }

        foreach (string badCase in new[] { "changed", "untrusted", "expired" })
        {
            string badAssertion = File.ReadAllText(Path.Combine(FixtureDir, badCase + ".xml"), new UTF8Encoding(false, true));
            using HttpResponseMessage bad = await SendSoap12Async(client, endpoint, TefcaNamespaces.Iti55Action, BuildEnvelope(endpoint, TefcaNamespaces.Iti55Action, iti55Body, badAssertion));
            Assert.NotEqual(HttpStatusCode.OK, bad.StatusCode);
        }

        List<AtnaAuditMessage> securedEvents = arr.DrainDecoded();
        Assert.Equal(5, securedEvents.Count);
        Assert.Equal(AtnaCodes.EventQuery, securedEvents[0].EventIdentification.EventId.CsdCode);
        Assert.Equal(AtnaCodes.Iti55, securedEvents[0].EventIdentification.EventTypeCodes![0].CsdCode);
        Assert.Equal(AtnaCodes.OutcomeSuccess, securedEvents[0].EventIdentification.EventOutcomeIndicator);
        Assert.Equal("Zoë & 李", securedEvents[0].ActiveParticipants[2].UserName);
        Assert.Equal("urn:oid:2.25.6659001", securedEvents[0].ActiveParticipants[2].AlternativeUserId);
        Assert.Equal("46255001", securedEvents[0].ActiveParticipants[2].RoleIdCodes![0].CsdCode);
        Assert.Equal(
            "urn:oid:2.25.6659002",
            securedEvents[0].ParticipantObjectIdentifications![1].ParticipantObjectDetails![0].DecodeUtf8());

        for (int i = 1; i < securedEvents.Count; i++)
        {
            Assert.Equal(AtnaCodes.EventSecurityAlert, securedEvents[i].EventIdentification.EventId.CsdCode);
            Assert.NotEqual(AtnaCodes.OutcomeSuccess, securedEvents[i].EventIdentification.EventOutcomeIndicator, StringComparer.Ordinal);
            string serialized = StxSerializer.Serialize(securedEvents[i], AtnaXmlContext.Default);
            Assert.DoesNotContain("saml2:Assertion", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("SignatureValue", serialized, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-47", serialized, StringComparison.Ordinal);
        }

        // 2. Plain SOAP 1.2 host verifying ITI-38, ITI-39, ITI-80 emission and RFC 5424/6587 framing
        var plainArr = new AtnaLoopbackArrReceiver();
        await using WebApplication plainApp = await StartGatewayHostAsync(xuaOptions: null, plainArr);
        var plainEndpoint = new Uri(new Uri(plainApp.Urls.Single()), "/ihe/gateway");

        string iti38Body = StxSerializer.Serialize(TefcaSyntheticFixtures.CreateIti38Request(), TefcaXmlContext.Default);
        string iti39Body = StxSerializer.Serialize(TefcaSyntheticFixtures.CreateIti39Request(), TefcaXmlContext.Default);
        string iti80Body = StxSerializer.Serialize(TefcaSyntheticFixtures.CreateBenchmarkIti80Request(payloadSizeBytes: 2048), TefcaXmlContext.Default);

        using (HttpResponseMessage r38 = await SendSoap12Async(client, plainEndpoint, TefcaNamespaces.Iti38Action, BuildEnvelope(plainEndpoint, TefcaNamespaces.Iti38Action, iti38Body, null)))
            Assert.Equal(HttpStatusCode.OK, r38.StatusCode);
        using (HttpResponseMessage r39 = await SendSoap12Async(client, plainEndpoint, TefcaNamespaces.Iti39Action, BuildEnvelope(plainEndpoint, TefcaNamespaces.Iti39Action, iti39Body, null)))
            Assert.Equal(HttpStatusCode.OK, r39.StatusCode);
        using (HttpResponseMessage r80 = await SendSoap12Async(client, plainEndpoint, TefcaNamespaces.Iti80Action, BuildEnvelope(plainEndpoint, TefcaNamespaces.Iti80Action, iti80Body, null)))
            Assert.Equal(HttpStatusCode.OK, r80.StatusCode);

        List<AtnaAuditMessage> txEvents = plainArr.DrainDecoded();
        Assert.Equal(3, txEvents.Count);
        Assert.Equal([AtnaCodes.Iti38, AtnaCodes.Iti39, AtnaCodes.Iti80],
            txEvents.Select(static e => e.EventIdentification.EventTypeCodes![0].CsdCode),
            StringComparer.Ordinal);
        Assert.Equal(AtnaCodes.EventQuery, txEvents[0].EventIdentification.EventId.CsdCode);
        Assert.Equal(AtnaCodes.EventExport, txEvents[1].EventIdentification.EventId.CsdCode);
        Assert.Equal(AtnaCodes.EventImport, txEvents[2].EventIdentification.EventId.CsdCode);
        Assert.NotNull(txEvents[0].ParticipantObjectIdentifications![1].ParticipantObjectQuery);
    }

    private static async Task<WebApplication> StartGatewayHostAsync(XuaSamlValidationOptions? xuaOptions, AtnaLoopbackArrReceiver arr)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddServiceModelServices();
        builder.Services.AddSingleton(arr);
        builder.Services.AddTransient<AtnaCoreWcfGatewayService>();

        WebApplication app = builder.Build();
        if (xuaOptions is not null)
            app.UseSystemTextXmlXuaSecurity(xuaOptions);

        ServiceModelApplicationBuilderExtensions.UseServiceModel((IApplicationBuilder)app, sm =>
        {
            var binding = new CustomBinding(
                new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                new HttpTransportBindingElement { MaxReceivedMessageSize = 8 * 1024 * 1024, MaxBufferSize = 8 * 1024 * 1024 });
            sm.AddService<AtnaCoreWcfGatewayService>();
            sm.AddServiceEndpoint<AtnaCoreWcfGatewayService, IAtnaCoreWcfGatewayService>(binding, "/ihe/gateway");
        });

        await app.StartAsync();
        return app;
    }

    private static string BuildEnvelope(Uri to, string action, string bodyXml, string? assertionXml)
    {
        string msgId = "urn:uuid:" + Guid.NewGuid().ToString("D");
        string secHeader = assertionXml is null
            ? string.Empty
            : $"<wsse:Security xmlns:wsse=\"{CarequalityNamespaces.Wsse}\" s:mustUnderstand=\"1\">{assertionXml}</wsse:Security>";
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
            $"<a:MessageID>{msgId}</a:MessageID>" +
            "<a:ReplyTo><a:Address>http://www.w3.org/2005/08/addressing/anonymous</a:Address></a:ReplyTo>" +
            $"<a:To s:mustUnderstand=\"1\">{to}</a:To>" +
            secHeader +
            "</s:Header>" +
            $"<s:Body>{bodyXml}</s:Body>" +
            "</s:Envelope>";
    }

    private static async Task<HttpResponseMessage> SendSoap12Async(HttpClient client, Uri endpoint, string action, string envelope)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml"),
        };
        req.Content.Headers.ContentType!.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        return await client.SendAsync(req);
    }

    private static string LocateXuaFixtureDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "tools", "XuaVerification", "fixtures");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate tools/XuaVerification/fixtures.");
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
