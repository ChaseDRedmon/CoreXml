using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Healthcare.Contracts.Carequality;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using CoreWCF.Channels;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using BclSerializer = System.Xml.Serialization.XmlSerializer;

namespace System.Text.Xml.IntegrationBenchmarks;

[ApiController]
[Route("carequality")]
public sealed class CarequalityBenchmarkController : ControllerBase
{
    private static readonly BclSerializer s_bclCcda = new(typeof(CcdaClinicalDocument));
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    [HttpPost("ccda")]
    public ActionResult<CcdaClinicalDocument> EchoCcda([FromBody] CcdaClinicalDocument doc) =>
        doc.Component?.StructuredBody?.Components is { Count: 5 } ? Ok(doc) : BadRequest();

    [HttpPost("unwrap-iti39/{mode}")]
    public ActionResult<CcdaClinicalDocument> UnwrapIti39(string mode, [FromBody] Iti39RetrieveDocumentSetResponse resp)
    {
        if (resp.DocumentResponses is not { Count: > 0 } docs || docs[0].Document is not { Length: > 0 } rawDoc)
            return BadRequest();
        CcdaClinicalDocument? ccda = mode switch
        {
            "native" => DeserializeBclCcda(rawDoc),
            "stx-reflection" => XmlSerializer.Deserialize<CcdaClinicalDocument>(rawDoc.AsSpan(), s_stxOptions),
            "stx-sourcegen" => XmlSerializer.Deserialize<CcdaClinicalDocument>(rawDoc.AsSpan(), CarequalityXmlContext.Default),
            _ => null
        };
        return ccda?.Component?.StructuredBody?.Components is { Count: 5 } ? Ok(ccda) : BadRequest();
    }

    private static CcdaClinicalDocument? DeserializeBclCcda(byte[] rawDoc)
    {
        using var ms = new MemoryStream(rawDoc, writable: false);
        using var xr = System.Xml.XmlReader.Create(ms, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        return (CcdaClinicalDocument?)s_bclCcda.Deserialize(xr);
    }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchCqIti55SoapRequest
{
    [global::CoreWCF.MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader? Security { get; set; }

    [global::CoreWCF.MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest? Request { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchCqIti38SoapRequest
{
    [global::CoreWCF.MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader? Security { get; set; }

    [global::CoreWCF.MessageBodyMember(Name = "AdhocQueryRequest", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryRequest? Request { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchCqIti39SoapRequest
{
    [global::CoreWCF.MessageHeader(Name = "Security", Namespace = CarequalityNamespaces.Wsse)]
    public WsseSecurityHeader? Security { get; set; }

    [global::CoreWCF.MessageBodyMember(Name = "RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetRequest? Request { get; set; }
}

[global::CoreWCF.ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[global::CoreWCF.XmlSerializerFormat]
public interface INativeCarequalityBenchSoap
{
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    BenchIti55SoapResponse Iti55(BenchCqIti55SoapRequest request);

    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    BenchIti38SoapResponse Iti38(BenchCqIti38SoapRequest request);

    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    BenchIti39SoapResponse Iti39(BenchCqIti39SoapRequest request);
}

[global::CoreWCF.ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[global::CoreWCF.XmlSerializerFormat]
public interface IStxReflectionCarequalityBenchSoap
{
    [UseSystemTextXml]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    BenchIti55SoapResponse Iti55(BenchCqIti55SoapRequest request);

    [UseSystemTextXml]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    BenchIti38SoapResponse Iti38(BenchCqIti38SoapRequest request);

    [UseSystemTextXml]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    BenchIti39SoapResponse Iti39(BenchCqIti39SoapRequest request);
}

[global::CoreWCF.ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[global::CoreWCF.XmlSerializerFormat]
public interface IStxSourceGenCarequalityBenchSoap
{
    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    BenchIti55SoapResponse Iti55(BenchCqIti55SoapRequest request);

    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    BenchIti38SoapResponse Iti38(BenchCqIti38SoapRequest request);

    [UseSystemTextXml(typeof(CarequalityXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    BenchIti39SoapResponse Iti39(BenchCqIti39SoapRequest request);
}

public sealed class CarequalityBenchSoapService :
    INativeCarequalityBenchSoap,
    IStxReflectionCarequalityBenchSoap,
    IStxSourceGenCarequalityBenchSoap
{
    private static readonly BenchIti55SoapResponse s_iti55Resp = new() { Response = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1) };
    private static readonly BenchIti38SoapResponse s_iti38Resp50 = new() { Response = TefcaSyntheticFixtures.CreateIti38Response(entryCount: 50) };
    private static readonly BenchIti39SoapResponse s_iti39RespCcda250K = new() { Response = CarequalitySyntheticFixtures.CreateQbdxIti39ResponseWithCcda(entriesPerSection: 92) };

    private static void EnsureXua(WsseSecurityHeader? security)
    {
        if (security?.Assertion?.AttributeStatements is not [{ Attributes.Count: 7 }])
            throw new InvalidOperationException("Missing Carequality XUA SAML 2.0 assertion.");
    }

    public BenchIti55SoapResponse Iti55(BenchCqIti55SoapRequest request)
    {
        EnsureXua(request?.Security);
        return request?.Request?.Id is null ? throw new InvalidOperationException("Missing ITI-55 Id.") : s_iti55Resp;
    }

    public BenchIti38SoapResponse Iti38(BenchCqIti38SoapRequest request)
    {
        EnsureXua(request?.Security);
        return request?.Request?.AdhocQuery?.Slots is not { Count: > 0 } ? throw new InvalidOperationException("Missing ITI-38 slots.") : s_iti38Resp50;
    }

    public BenchIti39SoapResponse Iti39(BenchCqIti39SoapRequest request)
    {
        EnsureXua(request?.Security);
        return request?.Request?.DocumentRequests is not { Count: > 0 } ? throw new InvalidOperationException("Missing ITI-39 requests.") : s_iti39RespCcda250K;
    }
}

internal static class CarequalityBenchmarks
{
    private static readonly string[] s_modes = ["native", "stx-reflection", "stx-sourcegen"];

    internal static async Task VerifyAllAsync()
    {
        Console.WriteLine("[e2e-verify] Carequality: verifying C-CDA R2.1 (30k/250k/1.5m), ITI-39->C-CDA unwrap, & CoreWCF SOAP 1.2 + XUA SAML 2.0...");
        byte[] ccda30k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateCcdaDocument(10), CarequalityXmlContext.Default);
        byte[] ccda250k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateCcdaDocument(92), CarequalityXmlContext.Default);
        byte[] ccda1500k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateCcdaDocument(580), CarequalityXmlContext.Default);
        byte[] iti39Ccda250k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateQbdxIti39ResponseWithCcda(92), CarequalityXmlContext.Default);
        if (ccda1500k.Length < 1_500_000)
            throw new InvalidOperationException($"Expected >= 1.5 MiB C-CDA payload, got {ccda1500k.Length:N0} B.");

        foreach (string mode in s_modes)
        {
            await using WebApplication app = await StartAspNetHostAsync(mode).ConfigureAwait(false);
            using HttpClient http = CreateHttpClient(app.Urls.Single());
            byte[] r30 = await PostRawXmlAsync(http, "carequality/ccda", ccda30k).ConfigureAwait(false);
            byte[] r250 = await PostRawXmlAsync(http, "carequality/ccda", ccda250k).ConfigureAwait(false);
            byte[] r1500 = await PostRawXmlAsync(http, "carequality/ccda", ccda1500k).ConfigureAwait(false);
            byte[] rUnwrap = await PostRawXmlAsync(http, $"carequality/unwrap-iti39/{mode}", iti39Ccda250k).ConfigureAwait(false);

            var p30 = XmlSerializer.Deserialize<CcdaClinicalDocument>(r30.AsSpan(), CarequalityXmlContext.Default);
            var p250 = XmlSerializer.Deserialize<CcdaClinicalDocument>(r250.AsSpan(), CarequalityXmlContext.Default);
            var p1500 = XmlSerializer.Deserialize<CcdaClinicalDocument>(r1500.AsSpan(), CarequalityXmlContext.Default);
            var pUnwrap = XmlSerializer.Deserialize<CcdaClinicalDocument>(rUnwrap.AsSpan(), CarequalityXmlContext.Default);

            if (!HasValidCcdaSections(p30, 10) ||
                !HasValidCcdaSections(p250, 92) ||
                !HasValidCcdaSections(p1500, 580) ||
                !HasValidCcdaSections(pUnwrap, 92))
            {
                throw new InvalidOperationException($"[carequality/aspnetcore/{mode}] semantic verification failed.");
            }
            Console.WriteLine($"  [PASS] cq-aspnetcore/{mode}: ccda-30k ({r30.Length:N0} B), ccda-250k ({r250.Length:N0} B), ccda-1.5mb ({r1500.Length:N0} B), unwrap-iti39-250k ({rUnwrap.Length:N0} B)");
        }

        string wsseHeader = AddSoap12MustUnderstand(XmlSerializer.Serialize(CarequalitySyntheticFixtures.CreateXuaSecurityHeader(), CarequalityXmlContext.Default));
        string iti55Body = XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        string iti38Body = XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti38Request(), CarequalityXmlContext.Default);
        string iti39Body = XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti39Request(), CarequalityXmlContext.Default);

        using IWebHost soapHost = StartSoap12Host(singleMode: null);
        string soapBase = soapHost.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.First();
        using HttpClient soapClient = CreateHttpClient(soapBase);

        foreach (string mode in s_modes)
        {
            string path = SoapPath(mode);
            string toUrl = soapBase.TrimEnd('/') + path;
            byte[] r55 = await PostSoap12Async(soapClient, path, TefcaNamespaces.Iti55Action, BuildSoap12Envelope(TefcaNamespaces.Iti55Action, toUrl, wsseHeader, iti55Body)).ConfigureAwait(false);
            byte[] r38 = await PostSoap12Async(soapClient, path, TefcaNamespaces.Iti38Action, BuildSoap12Envelope(TefcaNamespaces.Iti38Action, toUrl, wsseHeader, iti38Body)).ConfigureAwait(false);
            byte[] r39 = await PostSoap12Async(soapClient, path, TefcaNamespaces.Iti39Action, BuildSoap12Envelope(TefcaNamespaces.Iti39Action, toUrl, wsseHeader, iti39Body)).ConfigureAwait(false);

            var s55 = XmlSerializer.Deserialize<Iti55PatientDiscoveryResponse>(ExtractSoap12BodyXml(r55), CarequalityXmlContext.Default);
            var s38 = XmlSerializer.Deserialize<Iti38AdhocQueryResponse>(ExtractSoap12BodyXml(r38), CarequalityXmlContext.Default);
            var s39 = XmlSerializer.Deserialize<Iti39RetrieveDocumentSetResponse>(ExtractSoap12BodyXml(r39), CarequalityXmlContext.Default);
            var innerCcda = s39?.DocumentResponses is { Count: > 0 } docs && docs[0].Document is { Length: > 0 } docBytes
                ? XmlSerializer.Deserialize<CcdaClinicalDocument>(docBytes.AsSpan(), CarequalityXmlContext.Default)
                : null;

            if (s55?.ControlActProcess?.Subjects?.Count != 1 ||
                s38?.RegistryObjectList?.ExtrinsicObjects?.Count != 50 ||
                !HasValidCcdaSections(innerCcda, 92))
            {
                throw new InvalidOperationException($"[carequality/corewcf/{mode}] SOAP 1.2 + XUA semantic verification failed.");
            }
            Console.WriteLine($"  [PASS] cq-corewcf-xua/{mode}: ITI-55 ({r55.Length:N0} B), ITI-38-50 ({r38.Length:N0} B), ITI-39-ccda250k ({r39.Length:N0} B)");
        }
    }

    internal static async Task<List<E2eBenchmarkRow>> RunBenchmarksAsync(BenchmarkMetrics metrics)
    {
        var results = new List<E2eBenchmarkRow>();
        byte[] ccda30k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateCcdaDocument(10), CarequalityXmlContext.Default);
        byte[] ccda250k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateCcdaDocument(92), CarequalityXmlContext.Default);
        byte[] ccda1500k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateCcdaDocument(580), CarequalityXmlContext.Default);
        byte[] iti39Ccda250k = XmlSerializer.SerializeToUtf8Bytes(CarequalitySyntheticFixtures.CreateQbdxIti39ResponseWithCcda(92), CarequalityXmlContext.Default);

        // 1. ASP.NET Core Raw XML: C-CDA R2.1 (30 KB / 250 KB / 1.5 MiB) + ITI-39->C-CDA unwrap pipeline
        foreach (string mode in s_modes)
        {
            Console.WriteLine($"[cq-aspnetcore] Benchmarking mode '{mode}'...");
            await using WebApplication app = await StartAspNetHostAsync(mode).ConfigureAwait(false);
            using HttpClient http = CreateHttpClient(app.Urls.Single());

            results.Add(await metrics.MeasureAsync("cq-aspnetcore", "ccda-30k", "POST", mode, 1, ccda30k.Length, 40, 200,
                () => SendRawPostDrainAsync(http, "carequality/ccda", ccda30k)).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("cq-aspnetcore", "ccda-250k", "POST", mode, 1, ccda250k.Length, 15, 60,
                () => SendRawPostDrainAsync(http, "carequality/ccda", ccda250k)).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("cq-aspnetcore", "ccda-1.5mb", "POST", mode, 1, ccda1500k.Length, 5, 15,
                () => SendRawPostDrainAsync(http, "carequality/ccda", ccda1500k)).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("cq-aspnetcore", "iti39-unwrap-ccda250k", "POST", mode, 1, iti39Ccda250k.Length, 15, 50,
                () => SendRawPostDrainAsync(http, $"carequality/unwrap-iti39/{mode}", iti39Ccda250k)).ConfigureAwait(false));
        }

        // 2. CoreWCF SOAP 1.2 + WS-Addressing 1.0 + XUA SAML 2.0
        string wsseHeader = AddSoap12MustUnderstand(XmlSerializer.Serialize(CarequalitySyntheticFixtures.CreateXuaSecurityHeader(), CarequalityXmlContext.Default));
        string iti55Body = XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti55Request(), CarequalityXmlContext.Default);
        string iti38Body = XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti38Request(), CarequalityXmlContext.Default);
        string iti39Body = XmlSerializer.Serialize(TefcaSyntheticFixtures.CreateIti39Request(), CarequalityXmlContext.Default);

        foreach (string mode in s_modes)
        {
            Console.WriteLine($"[cq-corewcf-xua] Benchmarking mode '{mode}'...");
            using IWebHost soapHost = StartSoap12Host(singleMode: mode);
            string soapBase = soapHost.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.First();
            using HttpClient http = CreateHttpClient(soapBase);
            string path = SoapPath(mode);
            string toUrl = soapBase.TrimEnd('/') + path;

            byte[] s55 = BuildSoap12Envelope(TefcaNamespaces.Iti55Action, toUrl, wsseHeader, iti55Body);
            byte[] s38 = BuildSoap12Envelope(TefcaNamespaces.Iti38Action, toUrl, wsseHeader, iti38Body);
            byte[] s39 = BuildSoap12Envelope(TefcaNamespaces.Iti39Action, toUrl, wsseHeader, iti39Body);

            results.Add(await metrics.MeasureAsync("cq-corewcf", "xua-iti55", "SOAP12", mode, 1, s55.Length, 80, 300,
                () => SendSoap12DrainAsync(http, path, TefcaNamespaces.Iti55Action, s55)).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("cq-corewcf", "xua-iti38-50", "SOAP12", mode, 1, s38.Length, 40, 150,
                () => SendSoap12DrainAsync(http, path, TefcaNamespaces.Iti38Action, s38)).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("cq-corewcf", "xua-iti39-ccda250k", "SOAP12", mode, 1, s39.Length, 25, 100,
                () => SendSoap12DrainAsync(http, path, TefcaNamespaces.Iti39Action, s39)).ConfigureAwait(false));
        }

        return results;
    }

    private static bool HasValidCcdaSections(CcdaClinicalDocument? doc, int expectedEntries) =>
        doc?.Component?.StructuredBody?.Components is { Count: 5 } sections &&
        sections.All(c => c.Section?.Entries?.Count == expectedEntries);

    private static string SoapPath(string mode) => mode switch
    {
        "native" => "/cq/native",
        "stx-reflection" => "/cq/stx-reflection",
        "stx-sourcegen" => "/cq/stx-sourcegen",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static string AddSoap12MustUnderstand(string wsseXml)
    {
        var el = XElement.Parse(wsseXml);
        XNamespace soap12 = "http://www.w3.org/2003/05/soap-envelope";
        el.SetAttributeValue(soap12 + "mustUnderstand", "1");
        return el.ToString(SaveOptions.DisableFormatting);
    }

    private static string ExtractSoap12BodyXml(byte[] soapEnvelopeUtf8)
    {
        var doc = XDocument.Parse(Encoding.UTF8.GetString(soapEnvelopeUtf8));
        XNamespace soap12 = "http://www.w3.org/2003/05/soap-envelope";
        XElement body = doc.Root?.Element(soap12 + "Body")
            ?? throw new InvalidOperationException("Missing SOAP 1.2 Body.");
        return body.Elements().First().ToString(SaveOptions.DisableFormatting);
    }

    private static byte[] BuildSoap12Envelope(string action, string toUrl, string extraHeaderXml, string bodyXml) =>
        Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{toUrl}</a:To>" +
            extraHeaderXml +
            "</s:Header>" +
            $"<s:Body>{bodyXml}</s:Body>" +
            "</s:Envelope>");

    private static async Task<WebApplication> StartAspNetHostAsync(string mode)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Limits.MaxRequestBodySize = 64 * 1024 * 1024;
            options.Listen(IPAddress.Loopback, 0);
        });

        IMvcCoreBuilder mvc = builder.Services.AddMvcCore()
            .AddApplicationPart(typeof(CarequalityBenchmarkController).Assembly);
        switch (mode)
        {
            case "native":
                mvc.AddXmlSerializerFormatters();
                break;
            case "stx-reflection":
                mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
                break;
            case "stx-sourcegen":
                mvc.AddSystemTextXmlFormatters(CarequalityXmlContext.Default);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }

        WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync().ConfigureAwait(false);
        return app;
    }

    private static IWebHost StartSoap12Host(string? singleMode)
    {
        IWebHost host = new WebHostBuilder()
            .UseKestrel(k =>
            {
                k.Limits.MaxRequestBodySize = 64 * 1024 * 1024;
                k.Listen(IPAddress.Loopback, 0);
            })
            .ConfigureLogging(l => l.ClearProviders())
            .ConfigureServices(services => services.AddServiceModelServices())
            .Configure(app =>
            {
                app.UseServiceModel(builder =>
                {
                    var binding = new CustomBinding(
                        new TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, Encoding.UTF8),
                        new HttpTransportBindingElement
                        {
                            MaxReceivedMessageSize = 32 * 1024 * 1024,
                            MaxBufferSize = 32 * 1024 * 1024,
                        });
                    builder.AddService<CarequalityBenchSoapService>();
                    if (singleMode is null or "native")
                        builder.AddServiceEndpoint<CarequalityBenchSoapService, INativeCarequalityBenchSoap>(binding, "/cq/native");
                    if (singleMode is null or "stx-reflection")
                        builder.AddServiceEndpoint<CarequalityBenchSoapService, IStxReflectionCarequalityBenchSoap>(binding, "/cq/stx-reflection");
                    if (singleMode is null or "stx-sourcegen")
                        builder.AddServiceEndpoint<CarequalityBenchSoapService, IStxSourceGenCarequalityBenchSoap>(binding, "/cq/stx-sourcegen");
                });
            })
            .Build();
        host.Start();
        return host;
    }

    private static HttpClient CreateHttpClient(string baseAddress)
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), MaxConnectionsPerServer = 32 };
        var client = new HttpClient(handler) { BaseAddress = new Uri(baseAddress), Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        return client;
    }

    private static async Task<byte[]> PostRawXmlAsync(HttpClient client, string path, byte[] payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(payload) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<byte[]> PostSoap12Async(HttpClient client, string path, string action, byte[] envelope)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(envelope) };
        var ct = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        ct.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        req.Content.Headers.ContentType = ct;
        using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<(int ResponseBytes, double TtfbMs)> SendRawPostDrainAsync(HttpClient client, string path, byte[] payload)
    {
        long t0 = Stopwatch.GetTimestamp();
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(payload) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        double ttfbMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        resp.EnsureSuccessStatusCode();
        int total = await DrainStreamAsync(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false)).ConfigureAwait(false);
        return (total, ttfbMs);
    }

    private static async Task<(int ResponseBytes, double TtfbMs)> SendSoap12DrainAsync(HttpClient client, string path, string action, byte[] envelope)
    {
        long t0 = Stopwatch.GetTimestamp();
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(envelope) };
        var ct = new MediaTypeHeaderValue("application/soap+xml") { CharSet = "utf-8" };
        ct.Parameters.Add(new NameValueHeaderValue("action", $"\"{action}\""));
        req.Content.Headers.ContentType = ct;
        using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        double ttfbMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        resp.EnsureSuccessStatusCode();
        int total = await DrainStreamAsync(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false)).ConfigureAwait(false);
        return (total, ttfbMs);
    }

    private static async Task<int> DrainStreamAsync(Stream stream)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                total += read;
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
