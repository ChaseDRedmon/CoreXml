using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.ServiceModel;
using System.Text;
using CoreXml.CoreWCF;
using CoreXml.Serialization;
using System.Xml;
using CoreWCF.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CoreXml.IntegrationBenchmarks;

[global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
[global::CoreWCF.XmlSerializerFormat]
public interface INativeSoapService
{
    [global::CoreWCF.OperationContract]
    E2eFlatDto EchoFlat(E2eFlatDto dto);

    [global::CoreWCF.OperationContract]
    E2eSoapOrderDto EchoOrder(E2eSoapOrderDto order);
}

[global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
[global::CoreWCF.XmlSerializerFormat]
public interface IStxReflectionSoapService
{
    [UseCoreXml]
    [global::CoreWCF.OperationContract]
    E2eFlatDto EchoFlat(E2eFlatDto dto);

    [UseCoreXml]
    [global::CoreWCF.OperationContract]
    E2eSoapOrderDto EchoOrder(E2eSoapOrderDto order);
}

[global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
[global::CoreWCF.XmlSerializerFormat]
public interface IStxSourceGenSoapService
{
    [UseCoreXml(typeof(E2eXmlContext))]
    [global::CoreWCF.OperationContract]
    E2eFlatDto EchoFlat(E2eFlatDto dto);

    [UseCoreXml(typeof(E2eXmlContext))]
    [global::CoreWCF.OperationContract]
    E2eSoapOrderDto EchoOrder(E2eSoapOrderDto order);
}

public sealed class E2eSoapService : INativeSoapService, IStxReflectionSoapService, IStxSourceGenSoapService
{
    public E2eFlatDto EchoFlat(E2eFlatDto dto) => dto;
    public E2eSoapOrderDto EchoOrder(E2eSoapOrderDto order) => order;
}

[DataContract(Namespace = "http://tempuri.org/")]
public sealed class E2eDataContractFlatDto
{
    [DataMember(Order = 0)] public int Id { get; set; }
    [DataMember(Order = 1)] public string Code { get; set; } = string.Empty;
    [DataMember(Order = 2)] public string Name { get; set; } = string.Empty;
    [DataMember(Order = 3)] public bool Active { get; set; }
    [DataMember(Order = 4)] public decimal Amount { get; set; }
    [DataMember(Order = 5)] public DateTime CreatedUtc { get; set; }
}

[XmlSourceGenerationOptions(UseDataContractAttributes = true)]
[XmlSerializable(typeof(E2eDataContractFlatDto))]
public partial class E2eDataContractXmlContext : XmlSerializerContext;

[global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
public interface INativeDataContractSoapService
{
    [global::CoreWCF.OperationContract]
    E2eDataContractFlatDto EchoFlatDc(E2eDataContractFlatDto dto);
}

[global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
public interface IStxReflectionDataContractSoapService
{
    [UseCoreXml]
    [global::CoreWCF.OperationContract]
    E2eDataContractFlatDto EchoFlatDc(E2eDataContractFlatDto dto);
}

[global::CoreWCF.ServiceContract(Namespace = "http://tempuri.org/")]
public interface IStxSourceGenDataContractSoapService
{
    [UseCoreXml(typeof(E2eDataContractXmlContext))]
    [global::CoreWCF.OperationContract]
    E2eDataContractFlatDto EchoFlatDc(E2eDataContractFlatDto dto);
}

public sealed class E2eDataContractSoapService : INativeDataContractSoapService, IStxReflectionDataContractSoapService, IStxSourceGenDataContractSoapService
{
    public E2eDataContractFlatDto EchoFlatDc(E2eDataContractFlatDto dto) => dto;
}

[ServiceContract(Namespace = "http://tempuri.org/", Name = "INativeDataContractSoapService")]
public interface IE2eNativeDcClient { [OperationContract] E2eDataContractFlatDto EchoFlatDc(E2eDataContractFlatDto dto); }
[ServiceContract(Namespace = "http://tempuri.org/", Name = "IStxReflectionDataContractSoapService")]
public interface IE2eReflDcClient { [OperationContract] E2eDataContractFlatDto EchoFlatDc(E2eDataContractFlatDto dto); }
[ServiceContract(Namespace = "http://tempuri.org/", Name = "IStxSourceGenDataContractSoapService")]
public interface IE2eGenDcClient { [OperationContract] E2eDataContractFlatDto EchoFlatDc(E2eDataContractFlatDto dto); }

[ServiceContract(Namespace = "http://tempuri.org/")]
[XmlSerializerFormat]
public interface IE2eNativeSoapClient
{
    [OperationContract(Action = "http://tempuri.org/INativeSoapService/EchoFlat", ReplyAction = "http://tempuri.org/INativeSoapService/EchoFlatResponse")]
    E2eFlatDto EchoFlat(E2eFlatDto dto);

    [OperationContract(Action = "http://tempuri.org/INativeSoapService/EchoOrder", ReplyAction = "http://tempuri.org/INativeSoapService/EchoOrderResponse")]
    E2eSoapOrderDto EchoOrder(E2eSoapOrderDto order);
}

[ServiceContract(Namespace = "http://tempuri.org/", Name = "IStxReflectionSoapService")]
[XmlSerializerFormat]
public interface IStxReflectionSoapClient
{
    [OperationContract]
    E2eFlatDto EchoFlat(E2eFlatDto dto);

    [OperationContract]
    E2eSoapOrderDto EchoOrder(E2eSoapOrderDto order);
}

[ServiceContract(Namespace = "http://tempuri.org/", Name = "IStxSourceGenSoapService")]
[XmlSerializerFormat]
public interface IStxSourceGenSoapClient
{
    [OperationContract]
    E2eFlatDto EchoFlat(E2eFlatDto dto);

    [OperationContract]
    E2eSoapOrderDto EchoOrder(E2eSoapOrderDto order);
}

internal static class CoreWcfBenchmarks
{
    private const string SoapEnvOpen = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body>";
    private const string SoapEnvClose = "</s:Body></s:Envelope>";
    private static readonly string[] s_modes = ["native", "stx-reflection", "stx-sourcegen"];
    private static readonly System.Xml.Serialization.XmlSerializer s_bclFlatReplySerializer =
        new(typeof(E2eFlatDto), new System.Xml.Serialization.XmlRootAttribute("EchoFlatResult") { Namespace = "http://tempuri.org/" });
    private static readonly System.Xml.Serialization.XmlSerializer s_bclOrderReplySerializer =
        new(typeof(E2eSoapOrderDto), new System.Xml.Serialization.XmlRootAttribute("EchoOrderResult") { Namespace = "http://tempuri.org/" });

    internal static async Task VerifyAllAsync()
    {
        Console.WriteLine("[e2e-verify] CoreWCF: verifying native, stx-reflection, stx-sourcegen across flat, 10, 256, 1mb...");
        using IWebHost host = StartCoreWcfHost(singleMode: null);
        string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.First();

        // 1. Verify full stock System.ServiceModel WCF client interop on all 3 endpoints
        VerifyWithWcfClient(baseUrl);

        // 2. Verify raw SOAP 1.1 envelopes (used for server-isolated timed benchmarks) return HTTP 200,
        // text/xml Content-Type, and full field-by-field semantic equality on every payload size.
        using HttpClient http = CreateSoapHttpClient(baseUrl);
        byte[] flatEnv = BuildFlatSoapEnvelope(E2eFixtures.Flat);
        byte[] order10Env = BuildOrderSoapEnvelope(E2eFixtures.Order10);
        byte[] order256Env = BuildOrderSoapEnvelope(E2eFixtures.Order256);
        byte[] order1MbEnv = BuildOrderSoapEnvelope(E2eFixtures.Order1MiB);
        E2eSoapOrderDto expected10 = E2eFixtures.ToSoapOrder(E2eFixtures.Order10);
        E2eSoapOrderDto expected256 = E2eFixtures.ToSoapOrder(E2eFixtures.Order256);
        E2eSoapOrderDto expected1Mb = E2eFixtures.ToSoapOrder(E2eFixtures.Order1MiB);

        foreach (string mode in s_modes)
        {
            (string path, string contractName) = EndpointForMode(mode);
            byte[] flatResp = await PostSoapAsync(http, path, $"\"http://tempuri.org/{contractName}/EchoFlat\"", flatEnv, mode).ConfigureAwait(false);
            byte[] o10Resp = await PostSoapAsync(http, path, $"\"http://tempuri.org/{contractName}/EchoOrder\"", order10Env, mode).ConfigureAwait(false);
            byte[] o256Resp = await PostSoapAsync(http, path, $"\"http://tempuri.org/{contractName}/EchoOrder\"", order256Env, mode).ConfigureAwait(false);
            byte[] o1MbResp = await PostSoapAsync(http, path, $"\"http://tempuri.org/{contractName}/EchoOrder\"", order1MbEnv, mode).ConfigureAwait(false);

            E2eFixtures.AssertFlatEqual(E2eFixtures.Flat, ParseSoapFlatReply(flatResp, $"corewcf/{mode}/flat"), $"corewcf/{mode}/flat");
            E2eFixtures.AssertSoapOrderEqual(expected10, ParseSoapOrderReply(o10Resp, $"corewcf/{mode}/order10"), $"corewcf/{mode}/order10");
            E2eFixtures.AssertSoapOrderEqual(expected256, ParseSoapOrderReply(o256Resp, $"corewcf/{mode}/order256"), $"corewcf/{mode}/order256");
            E2eFixtures.AssertSoapOrderEqual(expected1Mb, ParseSoapOrderReply(o1MbResp, $"corewcf/{mode}/order1mb"), $"corewcf/{mode}/order1mb");

            Console.WriteLine($"  [PASS] corewcf/{mode}: flat ({flatResp.Length} B), order10 ({o10Resp.Length} B), order256 ({o256Resp.Length} B), order1mb ({o1MbResp.Length:N0} B)");
        }

        // 3. Verify DataContract SOAP drop-in parity across native, stx-reflection, and stx-sourcegen
        VerifyDataContractWithWcfClient(baseUrl);
    }

    internal static async Task<List<E2eBenchmarkRow>> RunBenchmarksAsync(BenchmarkMetrics metrics)
    {
        var results = new List<E2eBenchmarkRow>();
        byte[] flatEnv = BuildFlatSoapEnvelope(E2eFixtures.Flat);
        byte[] order10Env = BuildOrderSoapEnvelope(E2eFixtures.Order10);
        byte[] order256Env = BuildOrderSoapEnvelope(E2eFixtures.Order256);
        byte[] order1MbEnv = BuildOrderSoapEnvelope(E2eFixtures.Order1MiB);

        foreach (string mode in s_modes)
        {
            Console.WriteLine($"[corewcf] Benchmarking mode '{mode}'...");
            using IWebHost host = StartCoreWcfHost(singleMode: mode);
            string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.First();
            using HttpClient http = CreateSoapHttpClient(baseUrl);
            (string path, string contractName) = EndpointForMode(mode);
            string flatAction = $"\"http://tempuri.org/{contractName}/EchoFlat\"";
            string orderAction = $"\"http://tempuri.org/{contractName}/EchoOrder\"";
            (string dcPath, string dcContractName) = DcEndpointForMode(mode);
            string dcAction = $"\"http://tempuri.org/{dcContractName}/EchoFlatDc\"";
            byte[] dcFlatEnv = BuildDcFlatSoapEnvelope(CreateDcFlatFixture());

            results.Add(await metrics.MeasureAsync(
                "corewcf", "dc-flat", "SOAP-DC", mode, concurrency: 1, dcFlatEnv.Length,
                warmupCount: 250, measureCount: 1_500,
                () => SendSoapDrainAsync(http, dcPath, dcAction, dcFlatEnv)).ConfigureAwait(false));

            results.Add(await metrics.MeasureAsync(
                "corewcf", "flat", "SOAP", mode, concurrency: 1, flatEnv.Length,
                warmupCount: 250, measureCount: 1_500,
                () => SendSoapDrainAsync(http, path, flatAction, flatEnv)).ConfigureAwait(false));

            results.Add(await metrics.MeasureAsync(
                "corewcf", "flat", "SOAP", mode, concurrency: 4, flatEnv.Length,
                warmupCount: 300, measureCount: 3_000,
                () => SendSoapDrainAsync(http, path, flatAction, flatEnv)).ConfigureAwait(false));

            results.Add(await metrics.MeasureAsync(
                "corewcf", "order-10", "SOAP", mode, concurrency: 1, order10Env.Length,
                warmupCount: 150, measureCount: 1_000,
                () => SendSoapDrainAsync(http, path, orderAction, order10Env)).ConfigureAwait(false));

            results.Add(await metrics.MeasureAsync(
                "corewcf", "order-256", "SOAP", mode, concurrency: 1, order256Env.Length,
                warmupCount: 80, measureCount: 400,
                () => SendSoapDrainAsync(http, path, orderAction, order256Env)).ConfigureAwait(false));

            long rss1Mb = await BenchmarkMetrics.MeasureIsolatedPeakRssKiBAsync("corewcf", mode, "1mb", "SOAP").ConfigureAwait(false);
            results.Add(await metrics.MeasureAsync(
                "corewcf", "order-1mb", "SOAP", mode, concurrency: 1, order1MbEnv.Length,
                warmupCount: 3, measureCount: 20,
                () => SendSoapDrainAsync(http, path, orderAction, order1MbEnv),
                isolatedPeakRssKiB: rss1Mb).ConfigureAwait(false));
        }

        return results;
    }

    internal static async Task RunIsolatedRssChildAsync(string mode, string payloadTag)
    {
        using IWebHost host = StartCoreWcfHost(singleMode: mode);
        string baseUrl = host.ServerFeatures.Get<IServerAddressesFeature>()!.Addresses.First();
        using HttpClient http = CreateSoapHttpClient(baseUrl);
        (string path, string contractName) = EndpointForMode(mode);
        string orderAction = $"\"http://tempuri.org/{contractName}/EchoOrder\"";
        byte[] env = BuildOrderSoapEnvelope(E2eFixtures.GetOrderByTag(payloadTag));

        for (int i = 0; i < 6; i++)
        {
            await SendSoapDrainAsync(http, path, orderAction, env).ConfigureAwait(false);
        }
        long peakKiB = BenchmarkMetrics.ReadCurrentProcessPeakRssKiB();
        Console.WriteLine($"PEAK_RSS_KIB={peakKiB}");
    }

    private static void VerifyWithWcfClient(string baseUrl)
    {
        var binding = new BasicHttpBinding
        {
            MaxReceivedMessageSize = 64 * 1024 * 1024,
            MaxBufferSize = 64 * 1024 * 1024,
            ReaderQuotas = XmlDictionaryReaderQuotas.Max
        };

        E2eSoapOrderDto soapOrder10 = E2eFixtures.ToSoapOrder(E2eFixtures.Order10);
        using (var nativeFactory = new ChannelFactory<IE2eNativeSoapClient>(binding, new EndpointAddress(baseUrl + "/soap/native.svc")))
        {
            var client = nativeFactory.CreateChannel();
            try
            {
                E2eFixtures.AssertFlatEqual(E2eFixtures.Flat, client.EchoFlat(E2eFixtures.Flat), "wcf-client/native/flat");
                E2eFixtures.AssertSoapOrderEqual(soapOrder10, client.EchoOrder(soapOrder10), "wcf-client/native/order10");
            }
            finally
            {
                CloseChannel((IClientChannel)client);
            }
        }

        using (var reflFactory = new ChannelFactory<IStxReflectionSoapClient>(binding, new EndpointAddress(baseUrl + "/soap/reflection.svc")))
        {
            var client = reflFactory.CreateChannel();
            try
            {
                E2eFixtures.AssertFlatEqual(E2eFixtures.Flat, client.EchoFlat(E2eFixtures.Flat), "wcf-client/stx-reflection/flat");
                E2eFixtures.AssertSoapOrderEqual(soapOrder10, client.EchoOrder(soapOrder10), "wcf-client/stx-reflection/order10");
            }
            finally
            {
                CloseChannel((IClientChannel)client);
            }
        }

        using (var genFactory = new ChannelFactory<IStxSourceGenSoapClient>(binding, new EndpointAddress(baseUrl + "/soap/sourcegen.svc")))
        {
            var client = genFactory.CreateChannel();
            try
            {
                E2eFixtures.AssertFlatEqual(E2eFixtures.Flat, client.EchoFlat(E2eFixtures.Flat), "wcf-client/stx-sourcegen/flat");
                E2eFixtures.AssertSoapOrderEqual(soapOrder10, client.EchoOrder(soapOrder10), "wcf-client/stx-sourcegen/order10");
            }
            finally
            {
                CloseChannel((IClientChannel)client);
            }
        }
    }

    private static void CloseChannel(IClientChannel channel)
    {
        try
        {
            if (channel.State == CommunicationState.Faulted)
            {
                channel.Abort();
            }
            else
            {
                channel.Close();
            }
        }
        catch
        {
            channel.Abort();
        }
    }

    private static (string Path, string ContractName) EndpointForMode(string mode) => mode switch
    {
        "native" => ("/soap/native.svc", "INativeSoapService"),
        "stx-reflection" => ("/soap/reflection.svc", "IStxReflectionSoapService"),
        "stx-sourcegen" => ("/soap/sourcegen.svc", "IStxSourceGenSoapService"),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown mode.")
    };

    private static (string Path, string ContractName) DcEndpointForMode(string mode) => mode switch
    {
        "native" => ("/soap/dc-native.svc", "INativeDataContractSoapService"),
        "stx-reflection" => ("/soap/dc-reflection.svc", "IStxReflectionDataContractSoapService"),
        "stx-sourcegen" => ("/soap/dc-sourcegen.svc", "IStxSourceGenDataContractSoapService"),
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown mode.")
    };

    private static E2eDataContractFlatDto CreateDcFlatFixture() => new()
    {
        Id = E2eFixtures.Flat.Id,
        Code = E2eFixtures.Flat.Code,
        Name = E2eFixtures.Flat.Name,
        Active = E2eFixtures.Flat.Active,
        Amount = E2eFixtures.Flat.Amount,
        CreatedUtc = E2eFixtures.Flat.CreatedUtc,
    };

    private static byte[] BuildDcFlatSoapEnvelope(E2eDataContractFlatDto dto)
    {
        string body =
            SoapEnvOpen +
            "<EchoFlatDc xmlns=\"http://tempuri.org/\"><dto>" +
            $"<Id>{dto.Id}</Id>" +
            $"<Code>{EscapeXml(dto.Code)}</Code>" +
            $"<Name>{EscapeXml(dto.Name)}</Name>" +
            $"<Active>{(dto.Active ? "true" : "false")}</Active>" +
            $"<Amount>{dto.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}</Amount>" +
            $"<CreatedUtc>{dto.CreatedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)}</CreatedUtc>" +
            "</dto></EchoFlatDc>" +
            SoapEnvClose;
        return Encoding.UTF8.GetBytes(body);
    }

    private static void VerifyDataContractWithWcfClient(string baseUrl)
    {
        var binding = new BasicHttpBinding
        {
            MaxReceivedMessageSize = 64 * 1024 * 1024,
            MaxBufferSize = 64 * 1024 * 1024,
            ReaderQuotas = XmlDictionaryReaderQuotas.Max
        };
        E2eDataContractFlatDto expected = CreateDcFlatFixture();
        VerifyDc<IE2eNativeDcClient>(binding, baseUrl + "/soap/dc-native.svc", c => c.EchoFlatDc(expected), expected, "native");
        VerifyDc<IE2eReflDcClient>(binding, baseUrl + "/soap/dc-reflection.svc", c => c.EchoFlatDc(expected), expected, "stx-reflection");
        VerifyDc<IE2eGenDcClient>(binding, baseUrl + "/soap/dc-sourcegen.svc", c => c.EchoFlatDc(expected), expected, "stx-sourcegen");
    }

    private static void VerifyDc<TClient>(BasicHttpBinding binding, string url, Func<TClient, E2eDataContractFlatDto> call, E2eDataContractFlatDto expected, string mode)
        where TClient : class
    {
        using var factory = new ChannelFactory<TClient>(binding, new EndpointAddress(url));
        TClient client = factory.CreateChannel();
        try
        {
            E2eDataContractFlatDto actual = call(client);
            if (actual.Id != expected.Id || !string.Equals(actual.Code, expected.Code, StringComparison.Ordinal) ||
                !string.Equals(actual.Name, expected.Name, StringComparison.Ordinal) || actual.Active != expected.Active ||
                actual.Amount != expected.Amount || actual.CreatedUtc != expected.CreatedUtc)
            {
                throw new InvalidOperationException($"[corewcf-dc/{mode}] DataContract round-trip mismatch.");
            }
            Console.WriteLine($"  [PASS] corewcf-dc/{mode}: flat DataContract OK");
        }
        finally
        {
            CloseChannel((IClientChannel)client);
        }
    }

    private static IWebHost StartCoreWcfHost(string? singleMode)
    {
        IWebHost host = new WebHostBuilder()
            .ConfigureLogging(l => l.ClearProviders())
            .UseKestrel(options =>
            {
                options.AllowSynchronousIO = false;
                options.Limits.MaxRequestBodySize = 64 * 1024 * 1024;
                options.Listen(IPAddress.Loopback, 0);
            })
            .ConfigureServices(services => services.AddServiceModelServices())
            .Configure(app =>
            {
                var binding = new global::CoreWCF.BasicHttpBinding
                {
                    MaxReceivedMessageSize = 64 * 1024 * 1024,
                    MaxBufferSize = 64 * 1024 * 1024,
                    ReaderQuotas = XmlDictionaryReaderQuotas.Max
                };

                app.UseServiceModel(builder =>
                {
                    builder.AddService<E2eSoapService>();
                    if (singleMode is null || string.Equals(singleMode, "native", StringComparison.Ordinal))
                    {
                        builder.AddServiceEndpoint<E2eSoapService, INativeSoapService>(binding, "/soap/native.svc");
                    }
                    if (singleMode is null || string.Equals(singleMode, "stx-reflection", StringComparison.Ordinal))
                    {
                        builder.AddServiceEndpoint<E2eSoapService, IStxReflectionSoapService>(binding, "/soap/reflection.svc");
                    }
                    if (singleMode is null || string.Equals(singleMode, "stx-sourcegen", StringComparison.Ordinal))
                    {
                        builder.AddServiceEndpoint<E2eSoapService, IStxSourceGenSoapService>(binding, "/soap/sourcegen.svc");
                    }

                    builder.AddService<E2eDataContractSoapService>();
                    if (singleMode is null || string.Equals(singleMode, "native", StringComparison.Ordinal))
                    {
                        builder.AddServiceEndpoint<E2eDataContractSoapService, INativeDataContractSoapService>(binding, "/soap/dc-native.svc");
                    }
                    if (singleMode is null || string.Equals(singleMode, "stx-reflection", StringComparison.Ordinal))
                    {
                        builder.AddServiceEndpoint<E2eDataContractSoapService, IStxReflectionDataContractSoapService>(binding, "/soap/dc-reflection.svc");
                    }
                    if (singleMode is null || string.Equals(singleMode, "stx-sourcegen", StringComparison.Ordinal))
                    {
                        builder.AddServiceEndpoint<E2eDataContractSoapService, IStxSourceGenDataContractSoapService>(binding, "/soap/dc-sourcegen.svc");
                    }
                });
            })
            .Build();
        host.Start();
        return host;
    }

    private static HttpClient CreateSoapHttpClient(string baseUrl)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 32
        };
        return new HttpClient(handler)
        {
            BaseAddress = new Uri(baseUrl),
            Timeout = TimeSpan.FromMinutes(2)
        };
    }

    private static byte[] BuildFlatSoapEnvelope(E2eFlatDto dto)
    {
        string inner = XmlSerializer.Serialize(dto, E2eXmlContext.Default);
        // Strip outer <E2eFlatDto>...</E2eFlatDto> to wrap in <EchoFlat xmlns="http://tempuri.org/"><dto>...</dto></EchoFlat>
        int firstClose = inner.IndexOf('>', StringComparison.Ordinal);
        int lastOpen = inner.LastIndexOf("</", StringComparison.Ordinal);
        string bodyFields = inner.Substring(firstClose + 1, lastOpen - firstClose - 1);
        string soap = SoapEnvOpen + "<EchoFlat xmlns=\"http://tempuri.org/\"><dto>" + bodyFields + "</dto></EchoFlat>" + SoapEnvClose;
        return Encoding.UTF8.GetBytes(soap);
    }

    private static byte[] BuildOrderSoapEnvelope(E2eOrderDto order)
    {
        // Build stock-compatible SOAP body where <Lines><Line> elements inherit http://tempuri.org/
        var sb = new StringBuilder(order.Lines.Count * 140 + 256);
        sb.Append(SoapEnvOpen);
        sb.Append("<EchoOrder xmlns=\"http://tempuri.org/\"><order>");
        sb.Append("<OrderId>").Append(order.OrderId.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("</OrderId>");
        sb.Append("<Customer>").Append(EscapeXml(order.Customer)).Append("</Customer>");
        sb.Append("<Currency>").Append(EscapeXml(order.Currency)).Append("</Currency>");
        sb.Append("<Total>").Append(order.Total.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("</Total>");
        sb.Append("<CreatedUtc>").Append(order.CreatedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)).Append("</CreatedUtc>");
        sb.Append("<Lines>");
        foreach (E2eOrderLineDto line in order.Lines)
        {
            sb.Append("<Line><Sku>").Append(EscapeXml(line.Sku))
              .Append("</Sku><Description>").Append(EscapeXml(line.Description))
              .Append("</Description><Quantity>").Append(line.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture))
              .Append("</Quantity><UnitPrice>").Append(line.UnitPrice.ToString(System.Globalization.CultureInfo.InvariantCulture))
              .Append("</UnitPrice></Line>");
        }
        sb.Append("</Lines></order></EchoOrder>");
        sb.Append(SoapEnvClose);
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static string EscapeXml(string s) => s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static async Task<byte[]> PostSoapAsync(HttpClient client, string path, string soapAction, byte[] envelope, string mode)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(envelope)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
        req.Headers.TryAddWithoutValidation("SOAPAction", soapAction);
        using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(false);
        byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"[corewcf/{mode}] POST {path} returned {(int)resp.StatusCode}: {Encoding.UTF8.GetString(bytes)}");
        }
        if (!string.Equals(resp.Content.Headers.ContentType?.MediaType, "text/xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"[corewcf/{mode}] Expected text/xml Content-Type, got '{resp.Content.Headers.ContentType}'.");
        }
        return bytes;
    }

    private static async Task<(int ResponseBytes, double TtfbMs)> SendSoapDrainAsync(HttpClient client, string path, string soapAction, byte[] envelope)
    {
        long t0 = Stopwatch.GetTimestamp();
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(envelope)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-8" };
        req.Headers.TryAddWithoutValidation("SOAPAction", soapAction);
        using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        double ttfbMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        resp.EnsureSuccessStatusCode();
        Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                total += read;
            }
            return (total, ttfbMs);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static E2eFlatDto ParseSoapFlatReply(byte[] responseBytes, string label)
    {
        using var reader = XmlDictionaryReader.CreateTextReader(responseBytes, XmlDictionaryReaderQuotas.Max);
        MoveToSoapResultElement(reader, "EchoFlatResponse", "EchoFlatResult", label);
        return (E2eFlatDto?)s_bclFlatReplySerializer.Deserialize(reader)
            ?? throw new InvalidOperationException($"[{label}] Failed to deserialize SOAP EchoFlatResult.");
    }

    private static E2eSoapOrderDto ParseSoapOrderReply(byte[] responseBytes, string label)
    {
        using var reader = XmlDictionaryReader.CreateTextReader(responseBytes, XmlDictionaryReaderQuotas.Max);
        MoveToSoapResultElement(reader, "EchoOrderResponse", "EchoOrderResult", label);
        return (E2eSoapOrderDto?)s_bclOrderReplySerializer.Deserialize(reader)
            ?? throw new InvalidOperationException($"[{label}] Failed to deserialize SOAP EchoOrderResult.");
    }

    private static void MoveToSoapResultElement(XmlDictionaryReader reader, string responseWrapper, string resultElement, string label)
    {
        reader.MoveToContent();
        if (!reader.IsStartElement("Envelope", "http://schemas.xmlsoap.org/soap/envelope/"))
            throw new InvalidOperationException($"[{label}] Expected SOAP Envelope, got '{reader.LocalName}'.");
        reader.ReadStartElement();
        while (reader.NodeType == XmlNodeType.Element && !string.Equals(reader.LocalName, "Body", StringComparison.Ordinal))
            reader.Skip();
        if (!reader.IsStartElement("Body", "http://schemas.xmlsoap.org/soap/envelope/"))
            throw new InvalidOperationException($"[{label}] Missing SOAP Body.");
        reader.ReadStartElement();
        if (!reader.IsStartElement(responseWrapper, "http://tempuri.org/"))
            throw new InvalidOperationException($"[{label}] Expected '{responseWrapper}', got '{reader.LocalName}'.");
        reader.ReadStartElement();
        if (!reader.IsStartElement(resultElement, "http://tempuri.org/"))
            throw new InvalidOperationException($"[{label}] Expected '{resultElement}', got '{reader.LocalName}'.");
    }
}
