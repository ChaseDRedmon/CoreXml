using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.CoreWCF;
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

namespace System.Text.Xml.IntegrationBenchmarks;

[ApiController]
[Route("tefca")]
public sealed class TefcaBenchmarkController : ControllerBase
{
    private static readonly Iti55PatientDiscoveryResponse s_iti55Resp = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1);
    private static readonly Iti38AdhocQueryResponse s_iti38Resp50 = TefcaSyntheticFixtures.CreateIti38Response(entryCount: 50);
    private static readonly Iti39RetrieveDocumentSetResponse s_iti39Resp30K = TefcaSyntheticFixtures.CreateIti39Response(payloadSizeBytes: 30_000);
    private static readonly Iti39RetrieveDocumentSetResponse s_iti39Resp250K = TefcaSyntheticFixtures.CreateIti39Response(payloadSizeBytes: 250_000);
    private static readonly EbXmlRegistryResponse s_iti80Ok = TefcaSyntheticFixtures.CreateSuccessRegistryResponse();

    [HttpPost("iti55")]
    public ActionResult<Iti55PatientDiscoveryResponse> Iti55([FromBody] Iti55PatientDiscoveryRequest req) =>
        req.Id is null ? BadRequest() : Ok(s_iti55Resp);

    [HttpPost("iti38")]
    public ActionResult<Iti38AdhocQueryResponse> Iti38([FromBody] Iti38AdhocQueryRequest req) =>
        req.AdhocQuery is null ? BadRequest() : Ok(s_iti38Resp50);

    [HttpPost("iti39/30k")]
    public ActionResult<Iti39RetrieveDocumentSetResponse> Iti39Small([FromBody] Iti39RetrieveDocumentSetRequest req) =>
        req.DocumentRequests is null ? BadRequest() : Ok(s_iti39Resp30K);

    [HttpPost("iti39/250k")]
    public ActionResult<Iti39RetrieveDocumentSetResponse> Iti39Medium([FromBody] Iti39RetrieveDocumentSetRequest req) =>
        req.DocumentRequests is null ? BadRequest() : Ok(s_iti39Resp250K);

    [HttpPost("iti80")]
    public ActionResult<EbXmlRegistryResponse> Iti80([FromBody] Iti80ProvideAndRegisterDocumentSetRequest req) =>
        req.Documents is null || req.Documents.Count == 0 ? BadRequest() : Ok(s_iti80Ok);
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti55SoapRequest
{
    [global::CoreWCF.MessageBodyMember(Name = "PRPA_IN201305UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryRequest? Request { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti55SoapResponse
{
    [global::CoreWCF.MessageBodyMember(Name = "PRPA_IN201306UV02", Namespace = TefcaNamespaces.Hl7V3)]
    public Iti55PatientDiscoveryResponse? Response { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti38SoapRequest
{
    [global::CoreWCF.MessageBodyMember(Name = "AdhocQueryRequest", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryRequest? Request { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti38SoapResponse
{
    [global::CoreWCF.MessageBodyMember(Name = "AdhocQueryResponse", Namespace = TefcaNamespaces.EbXmlQuery)]
    public Iti38AdhocQueryResponse? Response { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti39SoapRequest
{
    [global::CoreWCF.MessageBodyMember(Name = "RetrieveDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetRequest? Request { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti39SoapResponse
{
    [global::CoreWCF.MessageBodyMember(Name = "RetrieveDocumentSetResponse", Namespace = TefcaNamespaces.XdsB)]
    public Iti39RetrieveDocumentSetResponse? Response { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti80SoapRequest
{
    [global::CoreWCF.MessageHeader(Name = "homeCommunityBlock", Namespace = TefcaNamespaces.Xdr)]
    public XdrHomeCommunityBlock? HomeCommunityBlock { get; set; }

    [global::CoreWCF.MessageBodyMember(Name = "ProvideAndRegisterDocumentSetRequest", Namespace = TefcaNamespaces.XdsB)]
    public Iti80ProvideAndRegisterDocumentSetRequest? Request { get; set; }
}

[global::CoreWCF.MessageContract(IsWrapped = false)]
public sealed class BenchIti80SoapResponse
{
    [global::CoreWCF.MessageBodyMember(Name = "RegistryResponse", Namespace = TefcaNamespaces.EbXmlRs)]
    public EbXmlRegistryResponse? Response { get; set; }
}

[global::CoreWCF.ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[global::CoreWCF.XmlSerializerFormat]
public interface INativeTefcaBenchSoap
{
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    BenchIti55SoapResponse Iti55(BenchIti55SoapRequest request);

    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    BenchIti38SoapResponse Iti38(BenchIti38SoapRequest request);

    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    BenchIti39SoapResponse Iti39(BenchIti39SoapRequest request);

    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    BenchIti80SoapResponse Iti80(BenchIti80SoapRequest request);
}

[global::CoreWCF.ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[global::CoreWCF.XmlSerializerFormat]
public interface IStxReflectionTefcaBenchSoap
{
    [UseSystemTextXml]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    BenchIti55SoapResponse Iti55(BenchIti55SoapRequest request);

    [UseSystemTextXml]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    BenchIti38SoapResponse Iti38(BenchIti38SoapRequest request);

    [UseSystemTextXml]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    BenchIti39SoapResponse Iti39(BenchIti39SoapRequest request);

    [UseSystemTextXml]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    BenchIti80SoapResponse Iti80(BenchIti80SoapRequest request);
}

[global::CoreWCF.ServiceContract(Namespace = TefcaNamespaces.XdsB)]
[global::CoreWCF.XmlSerializerFormat]
public interface IStxSourceGenTefcaBenchSoap
{
    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti55Action, ReplyAction = TefcaNamespaces.Iti55ReplyAction)]
    BenchIti55SoapResponse Iti55(BenchIti55SoapRequest request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti38Action, ReplyAction = TefcaNamespaces.Iti38ReplyAction)]
    BenchIti38SoapResponse Iti38(BenchIti38SoapRequest request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti39Action, ReplyAction = TefcaNamespaces.Iti39ReplyAction)]
    BenchIti39SoapResponse Iti39(BenchIti39SoapRequest request);

    [UseSystemTextXml(typeof(TefcaXmlContext))]
    [global::CoreWCF.OperationContract(Action = TefcaNamespaces.Iti80Action, ReplyAction = TefcaNamespaces.Iti80ReplyAction)]
    BenchIti80SoapResponse Iti80(BenchIti80SoapRequest request);
}

public sealed class TefcaBenchSoapImpl : INativeTefcaBenchSoap, IStxReflectionTefcaBenchSoap, IStxSourceGenTefcaBenchSoap
{
    private static readonly BenchIti55SoapResponse s_iti55Resp = new() { Response = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1) };
    private static readonly BenchIti38SoapResponse s_iti38Resp50 = new() { Response = TefcaSyntheticFixtures.CreateIti38Response(entryCount: 50) };
    private static readonly BenchIti39SoapResponse s_iti39Resp250K = new() { Response = TefcaSyntheticFixtures.CreateIti39Response(payloadSizeBytes: 250_000) };
    private static readonly BenchIti80SoapResponse s_iti80Resp = new() { Response = TefcaSyntheticFixtures.CreateSuccessRegistryResponse() };

    public BenchIti55SoapResponse Iti55(BenchIti55SoapRequest request) =>
        request?.Request?.Id is null ? throw new InvalidOperationException("Missing ITI-55 request Id.") : s_iti55Resp;

    public BenchIti38SoapResponse Iti38(BenchIti38SoapRequest request) =>
        request?.Request?.AdhocQuery?.Slots is not { Count: > 0 } ? throw new InvalidOperationException("Missing ITI-38 slots.") : s_iti38Resp50;

    public BenchIti39SoapResponse Iti39(BenchIti39SoapRequest request) =>
        request?.Request?.DocumentRequests is not { Count: > 0 } ? throw new InvalidOperationException("Missing ITI-39 DocumentRequests.") : s_iti39Resp250K;

    public BenchIti80SoapResponse Iti80(BenchIti80SoapRequest request)
    {
        if (request?.HomeCommunityBlock is null || string.IsNullOrEmpty(request.HomeCommunityBlock.HomeCommunityId))
            throw new InvalidOperationException("Missing ITI-80 xdr:homeCommunityBlock header.");
        if (request.Request?.Documents is not { Count: > 0 } || request.Request.Documents[0].Content is not { Length: > 0 })
            throw new InvalidOperationException("Missing ITI-80 document payload.");
        return s_iti80Resp;
    }
}

internal static class TefcaBenchmarks
{
    private static readonly string[] s_modes = ["native", "stx-reflection", "stx-sourcegen"];

    internal static async Task VerifyAllAsync()
    {
        Console.WriteLine("[e2e-verify] TEFCA/QHIN: verifying ASP.NET Core raw XML & CoreWCF SOAP 1.2 (ITI-55, ITI-38, ITI-39, ITI-80)...");
        byte[] iti55Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateIti55Request(), TefcaXmlContext.Default);
        byte[] iti38Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateIti38Request(), TefcaXmlContext.Default);
        byte[] iti39Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateIti39Request(), TefcaXmlContext.Default);
        byte[] iti80Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateBenchmarkIti80Request(payloadSizeBytes: 250_000), TefcaXmlContext.Default);

        foreach (string mode in s_modes)
        {
            await using WebApplication app = await StartAspNetHostAsync(mode).ConfigureAwait(false);
            using HttpClient http = CreateHttpClient(app.Urls.Single());
            byte[] r55 = await PostRawXmlAsync(http, "tefca/iti55", iti55Req).ConfigureAwait(false);
            byte[] r38 = await PostRawXmlAsync(http, "tefca/iti38", iti38Req).ConfigureAwait(false);
            byte[] r39 = await PostRawXmlAsync(http, "tefca/iti39/250k", iti39Req).ConfigureAwait(false);
            byte[] r80 = await PostRawXmlAsync(http, "tefca/iti80", iti80Req).ConfigureAwait(false);

            var parsed55 = XmlSerializer.Deserialize<Iti55PatientDiscoveryResponse>(r55.AsSpan(), TefcaXmlContext.Default);
            var parsed38 = XmlSerializer.Deserialize<Iti38AdhocQueryResponse>(r38.AsSpan(), TefcaXmlContext.Default);
            var parsed39 = XmlSerializer.Deserialize<Iti39RetrieveDocumentSetResponse>(r39.AsSpan(), TefcaXmlContext.Default);
            var parsed80 = XmlSerializer.Deserialize<EbXmlRegistryResponse>(r80.AsSpan(), TefcaXmlContext.Default);

            if (parsed55?.ControlActProcess?.Subjects?.Count != 1 ||
                parsed38?.RegistryObjectList?.ExtrinsicObjects?.Count != 50 ||
                parsed39?.DocumentResponses?[0].Document?.Length < 240_000 ||
                !string.Equals(parsed80?.Status, "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"[tefca/aspnetcore/{mode}] semantic verification failed.");
            }
            Console.WriteLine($"  [PASS] tefca-aspnetcore/{mode}: ITI-55 ({r55.Length:N0} B), ITI-38-50 ({r38.Length:N0} B), ITI-39-250k ({r39.Length:N0} B), ITI-80-250k ({r80.Length:N0} B)");
        }

        using IWebHost soapHost = StartSoap12Host(singleMode: null);
        string soapBase = soapHost.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.First();
        using var soapClient = new HttpClient { BaseAddress = new Uri(soapBase), Timeout = TimeSpan.FromMinutes(2) };
        foreach (string mode in s_modes)
        {
            string path = SoapPath(mode);
            string toUrl = soapBase.TrimEnd('/') + path;
            byte[] s55 = BuildSoap12Envelope(TefcaNamespaces.Iti55Action, toUrl, null, Encoding.UTF8.GetString(iti55Req));
            byte[] s38 = BuildSoap12Envelope(TefcaNamespaces.Iti38Action, toUrl, null, Encoding.UTF8.GetString(iti38Req));
            byte[] s39 = BuildSoap12Envelope(TefcaNamespaces.Iti39Action, toUrl, null, Encoding.UTF8.GetString(iti39Req));
            byte[] s80 = BuildSoap12Envelope(TefcaNamespaces.Iti80Action, toUrl, BuildXdrHeader(), Encoding.UTF8.GetString(iti80Req));

            byte[] r55 = await PostSoap12Async(soapClient, path, TefcaNamespaces.Iti55Action, s55).ConfigureAwait(false);
            byte[] r38 = await PostSoap12Async(soapClient, path, TefcaNamespaces.Iti38Action, s38).ConfigureAwait(false);
            byte[] r39 = await PostSoap12Async(soapClient, path, TefcaNamespaces.Iti39Action, s39).ConfigureAwait(false);
            byte[] r80 = await PostSoap12Async(soapClient, path, TefcaNamespaces.Iti80Action, s80).ConfigureAwait(false);

            var soap55 = XmlSerializer.Deserialize<Iti55PatientDiscoveryResponse>(ExtractSoap12BodyXml(r55), TefcaXmlContext.Default);
            var soap38 = XmlSerializer.Deserialize<Iti38AdhocQueryResponse>(ExtractSoap12BodyXml(r38), TefcaXmlContext.Default);
            var soap39 = XmlSerializer.Deserialize<Iti39RetrieveDocumentSetResponse>(ExtractSoap12BodyXml(r39), TefcaXmlContext.Default);
            var soap80 = XmlSerializer.Deserialize<EbXmlRegistryResponse>(ExtractSoap12BodyXml(r80), TefcaXmlContext.Default);

            if (soap55?.ControlActProcess?.Subjects?.Count != 1 ||
                soap38?.RegistryObjectList?.ExtrinsicObjects?.Count != 50 ||
                soap39?.DocumentResponses?[0].Document?.Length < 240_000 ||
                !string.Equals(soap80?.Status, "urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"[tefca/corewcf/{mode}] SOAP 1.2 semantic verification failed.");
            }
            Console.WriteLine($"  [PASS] tefca-corewcf-soap12/{mode}: ITI-55 ({r55.Length:N0} B), ITI-38-50 ({r38.Length:N0} B), ITI-39-250k ({r39.Length:N0} B), ITI-80-250k ({r80.Length:N0} B)");
        }
    }

    internal static async Task<List<E2eBenchmarkRow>> RunBenchmarksAsync()
    {
        var results = new List<E2eBenchmarkRow>();
        byte[] iti55Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateIti55Request(), TefcaXmlContext.Default);
        byte[] iti38Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateIti38Request(), TefcaXmlContext.Default);
        byte[] iti39Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateIti39Request(), TefcaXmlContext.Default);
        byte[] iti80Req = XmlSerializer.SerializeToUtf8Bytes(TefcaSyntheticFixtures.CreateBenchmarkIti80Request(payloadSizeBytes: 250_000), TefcaXmlContext.Default);

        // 1. ASP.NET Core Raw XML
        foreach (string mode in s_modes)
        {
            Console.WriteLine($"[tefca-aspnetcore] Benchmarking mode '{mode}'...");
            await using WebApplication app = await StartAspNetHostAsync(mode).ConfigureAwait(false);
            using HttpClient http = CreateHttpClient(app.Urls.Single());

            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-aspnetcore", "iti55-pd", "POST", mode, 1, iti55Req.Length, 100, 500,
                () => SendRawPostDrainAsync(http, "tefca/iti55", iti55Req)).ConfigureAwait(false));
            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-aspnetcore", "iti38-50", "POST", mode, 1, iti38Req.Length, 50, 200,
                () => SendRawPostDrainAsync(http, "tefca/iti38", iti38Req)).ConfigureAwait(false));
            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-aspnetcore", "iti39-30k", "POST", mode, 1, iti39Req.Length, 50, 300,
                () => SendRawPostDrainAsync(http, "tefca/iti39/30k", iti39Req)).ConfigureAwait(false));
            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-aspnetcore", "iti39-250k", "POST", mode, 1, iti39Req.Length, 30, 150,
                () => SendRawPostDrainAsync(http, "tefca/iti39/250k", iti39Req)).ConfigureAwait(false));
            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-aspnetcore", "iti80-250k", "POST", mode, 1, iti80Req.Length, 30, 150,
                () => SendRawPostDrainAsync(http, "tefca/iti80", iti80Req)).ConfigureAwait(false));
        }

        // 2. CoreWCF SOAP 1.2 + WS-Addressing 1.0
        foreach (string mode in s_modes)
        {
            Console.WriteLine($"[tefca-corewcf-soap12] Benchmarking mode '{mode}'...");
            using IWebHost soapHost = StartSoap12Host(singleMode: mode);
            string soapBase = soapHost.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.First();
            using HttpClient http = CreateHttpClient(soapBase);
            string path = SoapPath(mode);
            string toUrl = soapBase.TrimEnd('/') + path;

            byte[] s55 = BuildSoap12Envelope(TefcaNamespaces.Iti55Action, toUrl, null, Encoding.UTF8.GetString(iti55Req));
            byte[] s38 = BuildSoap12Envelope(TefcaNamespaces.Iti38Action, toUrl, null, Encoding.UTF8.GetString(iti38Req));
            byte[] s39 = BuildSoap12Envelope(TefcaNamespaces.Iti39Action, toUrl, null, Encoding.UTF8.GetString(iti39Req));
            byte[] s80 = BuildSoap12Envelope(TefcaNamespaces.Iti80Action, toUrl, BuildXdrHeader(), Encoding.UTF8.GetString(iti80Req));

            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-corewcf", "iti55-pd", "SOAP12", mode, 1, s55.Length, 100, 400,
                () => SendSoap12DrainAsync(http, path, TefcaNamespaces.Iti55Action, s55)).ConfigureAwait(false));
            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-corewcf", "iti38-50", "SOAP12", mode, 1, s38.Length, 50, 200,
                () => SendSoap12DrainAsync(http, path, TefcaNamespaces.Iti38Action, s38)).ConfigureAwait(false));
            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-corewcf", "iti39-250k", "SOAP12", mode, 1, s39.Length, 30, 150,
                () => SendSoap12DrainAsync(http, path, TefcaNamespaces.Iti39Action, s39)).ConfigureAwait(false));
            results.Add(await BenchmarkMetrics.MeasureAsync("tefca-corewcf", "iti80-250k", "SOAP12", mode, 1, s80.Length, 30, 150,
                () => SendSoap12DrainAsync(http, path, TefcaNamespaces.Iti80Action, s80)).ConfigureAwait(false));
        }

        return results;
    }

    private static string SoapPath(string mode) => mode switch
    {
        "native" => "/tefca/native",
        "stx-reflection" => "/tefca/stx-reflection",
        "stx-sourcegen" => "/tefca/stx-sourcegen",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static string ExtractSoap12BodyXml(byte[] soapEnvelopeUtf8)
    {
        var doc = XDocument.Parse(Encoding.UTF8.GetString(soapEnvelopeUtf8));
        XNamespace soap12 = "http://www.w3.org/2003/05/soap-envelope";
        XElement body = doc.Root?.Element(soap12 + "Body")
            ?? throw new InvalidOperationException("Missing SOAP 1.2 Body element.");
        XElement payload = body.Elements().FirstOrDefault()
            ?? throw new InvalidOperationException("Missing SOAP 1.2 Body payload element.");
        return payload.ToString(SaveOptions.DisableFormatting);
    }

    private static string BuildXdrHeader() =>
        $"<xdr:homeCommunityBlock xmlns:xdr=\"{TefcaNamespaces.Xdr}\" s:mustUnderstand=\"1\"><xdr:homeCommunityId>{TefcaSyntheticFixtures.SyntheticResponderCommunityOid}</xdr:homeCommunityId></xdr:homeCommunityBlock>";

    private static byte[] BuildSoap12Envelope(string action, string toUrl, string? extraHeaderXml, string bodyXml) =>
        Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\">" +
            "<s:Header>" +
            $"<a:Action s:mustUnderstand=\"1\">{action}</a:Action>" +
            $"<a:To s:mustUnderstand=\"1\">{toUrl}</a:To>" +
            (extraHeaderXml ?? "") +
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
            .AddApplicationPart(typeof(TefcaBenchmarkController).Assembly);
        switch (mode)
        {
            case "native":
                mvc.AddXmlSerializerFormatters();
                break;
            case "stx-reflection":
                mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
                break;
            case "stx-sourcegen":
                mvc.AddSystemTextXmlFormatters(TefcaXmlContext.Default);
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
            .ConfigureServices(services =>
            {
                services.AddServiceModelServices();
            })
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
                    builder.AddService<TefcaBenchSoapImpl>();
                    if (singleMode is null or "native")
                        builder.AddServiceEndpoint<TefcaBenchSoapImpl, INativeTefcaBenchSoap>(binding, "/tefca/native");
                    if (singleMode is null or "stx-reflection")
                        builder.AddServiceEndpoint<TefcaBenchSoapImpl, IStxReflectionTefcaBenchSoap>(binding, "/tefca/stx-reflection");
                    if (singleMode is null or "stx-sourcegen")
                        builder.AddServiceEndpoint<TefcaBenchSoapImpl, IStxSourceGenTefcaBenchSoap>(binding, "/tefca/stx-sourcegen");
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
