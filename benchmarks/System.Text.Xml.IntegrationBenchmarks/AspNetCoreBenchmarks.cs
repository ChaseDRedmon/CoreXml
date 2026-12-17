using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using BclXmlSerializer = System.Xml.Serialization.XmlSerializer;

namespace System.Text.Xml.IntegrationBenchmarks;

[ApiController]
[Route("api")]
public sealed class E2eController : ControllerBase
{
    [HttpPost("flat")]
    public ActionResult<E2eFlatDto> EchoFlat([FromBody] E2eFlatDto dto) => Ok(dto);

    [HttpPost("order")]
    public ActionResult<E2eOrderDto> EchoOrder([FromBody] E2eOrderDto order) => Ok(order);

    [HttpGet("order/{size}")]
    public ActionResult<E2eOrderDto> GetOrder(string size) => Ok(E2eFixtures.GetOrderByTag(size));
}

internal static class AspNetCoreBenchmarks
{
    private static readonly string[] s_modes = ["native", "stx-reflection", "stx-sourcegen"];
    private static readonly BclXmlSerializer s_bclFlatSerializer = new(typeof(E2eFlatDto));
    private static readonly BclXmlSerializer s_bclOrderSerializer = new(typeof(E2eOrderDto));

    internal static async Task VerifyAllAsync()
    {
        Console.WriteLine("[e2e-verify] ASP.NET Core: verifying native, stx-reflection, stx-sourcegen across flat, 10, 256, 1mb...");
        byte[] flatPayload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Flat, E2eXmlContext.Default);
        byte[] order10Payload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Order10, E2eXmlContext.Default);
        byte[] order256Payload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Order256, E2eXmlContext.Default);
        byte[] order1MbPayload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Order1MiB, E2eXmlContext.Default);

        if (order1MbPayload.Length < 900_000)
        {
            throw new InvalidOperationException($"Expected ~1 MiB order payload, got {order1MbPayload.Length} bytes.");
        }

        foreach (string mode in s_modes)
        {
            await using WebApplication app = await StartHostAsync(mode).ConfigureAwait(false);
            using HttpClient client = CreateClient(app.Urls.Single());

            // 1. Flat POST + XML echo
            byte[] flatResp = await PostXmlAsync(client, "api/flat", flatPayload, mode).ConfigureAwait(false);
            E2eFixtures.AssertFlatEqual(E2eFixtures.Flat, DeserializeFlatWithBoth(flatResp, mode), $"aspnetcore/{mode}/flat");

            // 2. Order 10 POST + GET
            byte[] order10Post = await PostXmlAsync(client, "api/order", order10Payload, mode).ConfigureAwait(false);
            E2eFixtures.AssertOrderEqual(E2eFixtures.Order10, DeserializeOrderWithBoth(order10Post, mode), $"aspnetcore/{mode}/order10/post");
            byte[] order10Get = await GetXmlAsync(client, "api/order/10", mode).ConfigureAwait(false);
            E2eFixtures.AssertOrderEqual(E2eFixtures.Order10, DeserializeOrderWithBoth(order10Get, mode), $"aspnetcore/{mode}/order10/get");

            // 3. Order 256 POST + GET
            byte[] order256Post = await PostXmlAsync(client, "api/order", order256Payload, mode).ConfigureAwait(false);
            E2eFixtures.AssertOrderEqual(E2eFixtures.Order256, DeserializeOrderWithBoth(order256Post, mode), $"aspnetcore/{mode}/order256/post");
            byte[] order256Get = await GetXmlAsync(client, "api/order/256", mode).ConfigureAwait(false);
            E2eFixtures.AssertOrderEqual(E2eFixtures.Order256, DeserializeOrderWithBoth(order256Get, mode), $"aspnetcore/{mode}/order256/get");

            // 4. Order 1 MiB POST + GET (streaming)
            byte[] order1MbPost = await PostXmlAsync(client, "api/order", order1MbPayload, mode).ConfigureAwait(false);
            E2eFixtures.AssertOrderEqual(E2eFixtures.Order1MiB, DeserializeOrderWithBoth(order1MbPost, mode), $"aspnetcore/{mode}/order1mb/post");
            byte[] order1MbGet = await GetXmlAsync(client, "api/order/1mb", mode).ConfigureAwait(false);
            E2eFixtures.AssertOrderEqual(E2eFixtures.Order1MiB, DeserializeOrderWithBoth(order1MbGet, mode), $"aspnetcore/{mode}/order1mb/get");

            Console.WriteLine($"  [PASS] aspnetcore/{mode}: flat ({flatResp.Length} B), order10 ({order10Get.Length} B), order256 ({order256Get.Length} B), order1mb ({order1MbGet.Length:N0} B)");
        }
    }

    internal static async Task<List<E2eBenchmarkRow>> RunBenchmarksAsync(BenchmarkMetrics metrics)
    {
        var results = new List<E2eBenchmarkRow>();
        byte[] flatPayload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Flat, E2eXmlContext.Default);
        byte[] order10Payload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Order10, E2eXmlContext.Default);
        byte[] order256Payload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Order256, E2eXmlContext.Default);
        byte[] order1MbPayload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Order1MiB, E2eXmlContext.Default);
        byte[] order10MbPayload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.Order10MiB, E2eXmlContext.Default);

        foreach (string mode in s_modes)
        {
            Console.WriteLine($"[aspnetcore] Benchmarking mode '{mode}'...");
            await using WebApplication app = await StartHostAsync(mode).ConfigureAwait(false);
            using HttpClient client = CreateClient(app.Urls.Single());

            // 1. Small flat RPC POST (c=1 and c=4)
            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "flat", "POST", mode, concurrency: 1, flatPayload.Length,
                warmupCount: 300, measureCount: 2_000,
                () => SendPostDrainAsync(client, "api/flat", flatPayload)).ConfigureAwait(false));

            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "flat", "POST", mode, concurrency: 4, flatPayload.Length,
                warmupCount: 400, measureCount: 4_000,
                () => SendPostDrainAsync(client, "api/flat", flatPayload)).ConfigureAwait(false));

            // 2. Medium nested DTO: Order(10) POST + GET
            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-10", "POST", mode, concurrency: 1, order10Payload.Length,
                warmupCount: 200, measureCount: 1_500,
                () => SendPostDrainAsync(client, "api/order", order10Payload)).ConfigureAwait(false));

            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-10", "GET", mode, concurrency: 1, 0,
                warmupCount: 200, measureCount: 1_500,
                () => SendGetDrainAsync(client, "api/order/10")).ConfigureAwait(false));

            // 3. Medium nested DTO: Order(256) POST + GET
            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-256", "POST", mode, concurrency: 1, order256Payload.Length,
                warmupCount: 100, measureCount: 600,
                () => SendPostDrainAsync(client, "api/order", order256Payload)).ConfigureAwait(false));

            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-256", "GET", mode, concurrency: 1, 0,
                warmupCount: 100, measureCount: 600,
                () => SendGetDrainAsync(client, "api/order/256")).ConfigureAwait(false));

            // 4. Large streaming 1 MiB POST + GET (with separate isolated peak RSS per operation)
            long rss1MbPost = await BenchmarkMetrics.MeasureIsolatedPeakRssKiBAsync("aspnetcore", mode, "1mb", "POST").ConfigureAwait(false);
            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-1mb", "POST", mode, concurrency: 1, order1MbPayload.Length,
                warmupCount: 5, measureCount: 30,
                () => SendPostDrainAsync(client, "api/order", order1MbPayload),
                isolatedPeakRssKiB: rss1MbPost).ConfigureAwait(false));

            long rss1MbGet = await BenchmarkMetrics.MeasureIsolatedPeakRssKiBAsync("aspnetcore", mode, "1mb", "GET").ConfigureAwait(false);
            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-1mb", "GET", mode, concurrency: 1, 0,
                warmupCount: 5, measureCount: 30,
                () => SendGetDrainAsync(client, "api/order/1mb"),
                isolatedPeakRssKiB: rss1MbGet).ConfigureAwait(false));

            // 5. Large streaming 10 MiB GET + POST (with separate isolated peak RSS per operation)
            long rss10MbGet = await BenchmarkMetrics.MeasureIsolatedPeakRssKiBAsync("aspnetcore", mode, "10mb", "GET").ConfigureAwait(false);
            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-10mb", "GET", mode, concurrency: 1, 0,
                warmupCount: 2, measureCount: 10,
                () => SendGetDrainAsync(client, "api/order/10mb"),
                isolatedPeakRssKiB: rss10MbGet).ConfigureAwait(false));

            long rss10MbPost = await BenchmarkMetrics.MeasureIsolatedPeakRssKiBAsync("aspnetcore", mode, "10mb", "POST").ConfigureAwait(false);
            results.Add(await metrics.MeasureAsync(
                "aspnetcore", "order-10mb", "POST", mode, concurrency: 1, order10MbPayload.Length,
                warmupCount: 1, measureCount: 5,
                () => SendPostDrainAsync(client, "api/order", order10MbPayload),
                isolatedPeakRssKiB: rss10MbPost).ConfigureAwait(false));
        }

        return results;
    }

    internal static async Task RunIsolatedRssChildAsync(string mode, string payloadTag, string operation)
    {
        await using WebApplication app = await StartHostAsync(mode).ConfigureAwait(false);
        using HttpClient client = CreateClient(app.Urls.Single());
        int iterations = string.Equals(payloadTag, "10mb", StringComparison.Ordinal) ? 4 : 10;

        if (string.Equals(operation, "POST", StringComparison.OrdinalIgnoreCase))
        {
            byte[] payload = XmlSerializer.SerializeToUtf8Bytes(E2eFixtures.GetOrderByTag(payloadTag), E2eXmlContext.Default);
            for (int i = 0; i < iterations; i++)
            {
                await SendPostDrainAsync(client, "api/order", payload).ConfigureAwait(false);
            }
        }
        else
        {
            for (int i = 0; i < iterations; i++)
            {
                await SendGetDrainAsync(client, $"api/order/{payloadTag}").ConfigureAwait(false);
            }
        }
        long peakKiB = BenchmarkMetrics.ReadCurrentProcessPeakRssKiB();
        Console.WriteLine($"PEAK_RSS_KIB={peakKiB}");
    }

    private static async Task<WebApplication> StartHostAsync(string mode)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Limits.MaxRequestBodySize = 64 * 1024 * 1024;
            options.Listen(IPAddress.Loopback, 0);
        });

        IMvcCoreBuilder mvc = builder.Services.AddMvcCore()
            .AddApplicationPart(typeof(E2eController).Assembly);

        switch (mode)
        {
            case "native":
                mvc.AddXmlSerializerFormatters();
                break;
            case "stx-reflection":
                mvc.AddSystemTextXmlFormatters();
                break;
            case "stx-sourcegen":
                mvc.AddSystemTextXmlFormatters(E2eXmlContext.Default);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown mode.");
        }

        WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync().ConfigureAwait(false);
        return app;
    }

    private static HttpClient CreateClient(string baseAddress)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 32
        };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(baseAddress),
            Timeout = TimeSpan.FromMinutes(2)
        };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
        return client;
    }

    private static async Task<byte[]> PostXmlAsync(HttpClient client, string path, byte[] payload, string mode)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(payload)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK)
        {
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            throw new InvalidOperationException($"[aspnetcore/{mode}] POST {path} returned {(int)resp.StatusCode}: {body}");
        }
        if (!string.Equals(resp.Content.Headers.ContentType?.MediaType, "application/xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"[aspnetcore/{mode}] Expected application/xml, got '{resp.Content.Headers.ContentType}'.");
        }
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<byte[]> GetXmlAsync(HttpClient client, string path, string mode)
    {
        using HttpResponseMessage resp = await client.GetAsync(path).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.OK)
        {
            string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            throw new InvalidOperationException($"[aspnetcore/{mode}] GET {path} returned {(int)resp.StatusCode}: {body}");
        }
        if (!string.Equals(resp.Content.Headers.ContentType?.MediaType, "application/xml", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"[aspnetcore/{mode}] Expected application/xml, got '{resp.Content.Headers.ContentType}'.");
        }
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<(int ResponseBytes, double TtfbMs)> SendPostDrainAsync(HttpClient client, string path, byte[] payload)
    {
        long t0 = Stopwatch.GetTimestamp();
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(payload)
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        double ttfbMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        resp.EnsureSuccessStatusCode();
        int total = await DrainStreamAsync(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false)).ConfigureAwait(false);
        return (total, ttfbMs);
    }

    private static async Task<(int ResponseBytes, double TtfbMs)> SendGetDrainAsync(HttpClient client, string path)
    {
        long t0 = Stopwatch.GetTimestamp();
        using HttpResponseMessage resp = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        double ttfbMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        resp.EnsureSuccessStatusCode();
        int total = await DrainStreamAsync(await resp.Content.ReadAsStreamAsync().ConfigureAwait(false)).ConfigureAwait(false);
        return (total, ttfbMs);
    }

    private static async Task<int> DrainStreamAsync(Stream stream)
    {
        byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
            {
                total += read;
            }
            return total;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buffer);
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static E2eFlatDto DeserializeFlatWithBoth(byte[] xmlBytes, string mode)
    {
        var stx = XmlSerializer.Deserialize<E2eFlatDto>(xmlBytes.AsSpan())
            ?? throw new InvalidOperationException($"[{mode}] STX returned null E2eFlatDto.");
        using var ms = new MemoryStream(xmlBytes, writable: false);
        using var xr = System.Xml.XmlReader.Create(ms, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        var bcl = (E2eFlatDto?)s_bclFlatSerializer.Deserialize(xr)
            ?? throw new InvalidOperationException($"[{mode}] Native XmlSerializer returned null E2eFlatDto.");
        E2eFixtures.AssertFlatEqual(bcl, stx, $"cross-check/{mode}/flat");
        return stx;
    }

    private static E2eOrderDto DeserializeOrderWithBoth(byte[] xmlBytes, string mode)
    {
        var stx = XmlSerializer.Deserialize<E2eOrderDto>(xmlBytes.AsSpan())
            ?? throw new InvalidOperationException($"[{mode}] STX returned null E2eOrderDto.");
        using var ms = new MemoryStream(xmlBytes, writable: false);
        using var xr = System.Xml.XmlReader.Create(ms, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        var bcl = (E2eOrderDto?)s_bclOrderSerializer.Deserialize(xr)
            ?? throw new InvalidOperationException($"[{mode}] Native XmlSerializer returned null E2eOrderDto.");
        E2eFixtures.AssertOrderEqual(bcl, stx, $"cross-check/{mode}/order");
        return stx;
    }
}
