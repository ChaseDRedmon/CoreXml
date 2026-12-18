using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Text.Xml.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using BclSerializer = System.Xml.Serialization.XmlSerializer;

namespace System.Text.Xml.IntegrationBenchmarks;

[ApiController]
[Route("fhir")]
public sealed class FhirDirectoryBenchmarkController : ControllerBase
{
    private static readonly FhirBundle s_bundle50 = FhirDirectoryFixtures.CreateDirectoryBundle(50);
    private static readonly FhirBundle s_bundle500 = FhirDirectoryFixtures.CreateDirectoryBundle(500);
    private static readonly FhirBundle s_bundle5000 = FhirDirectoryFixtures.CreateDirectoryBundle(5_000);

    [HttpGet("Organization")]
    [Produces(FhirNamespaces.FhirXmlMediaType, "application/xml")]
    public ActionResult<FhirBundle> GetOrganizations([FromQuery(Name = "_count")] int count = 50) => count switch
    {
        50 => Ok(s_bundle50),
        500 => Ok(s_bundle500),
        5_000 => Ok(s_bundle5000),
        _ => BadRequest()
    };

    [HttpPost("Bundle")]
    [Consumes(FhirNamespaces.FhirXmlMediaType, "application/xml")]
    [Produces(FhirNamespaces.FhirXmlMediaType, "application/xml")]
    public ActionResult<FhirBundle> PostBundle([FromBody] FhirBundle bundle) =>
        bundle.Entries is { Count: > 0 } ? Ok(bundle) : BadRequest();
}

internal static class FhirDirectoryBenchmarks
{
    private static readonly string[] s_modes = ["native", "stx-reflection", "stx-sourcegen"];
    private static readonly BclSerializer s_bclBundle = new(typeof(FhirBundle));
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };
    private static readonly System.Xml.XmlReaderSettings s_bclReaderSettings = new()
    {
        DtdProcessing = System.Xml.DtdProcessing.Prohibit,
        XmlResolver = null,
        CloseInput = false,
    };
    private static MemoryStream? s_reusableStream;

    internal static async Task VerifyAllAsync()
    {
        Console.WriteLine("[e2e-verify] Sequoia FHIR R4 Directory: verifying GET/POST application/fhir+xml (50/500/5000 entries) & HttpClient sync...");
        byte[] b50 = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(50), FhirDirectoryXmlContext.Default);
        byte[] b500 = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(500), FhirDirectoryXmlContext.Default);
        byte[] b5000 = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(5_000), FhirDirectoryXmlContext.Default);

        if (b5000.Length < 7_500_000)
            throw new InvalidOperationException($"Expected at least 7,500,000 bytes for the 5,000-entry FHIR Bundle, got {b5000.Length:N0} B.");

        foreach (string mode in s_modes)
        {
            await using WebApplication app = await StartHostAsync(mode).ConfigureAwait(false);
            using HttpClient http = CreateHttpClient(app.Urls.Single());

            byte[] g50 = await GetFhirXmlAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=50", mode).ConfigureAwait(false);
            byte[] g500 = await GetFhirXmlAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=500", mode).ConfigureAwait(false);
            byte[] g5000 = await GetFhirXmlAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=5000", mode).ConfigureAwait(false);
            byte[] p50 = await PostFhirXmlAsync(http, "fhir/Bundle", b50, mode).ConfigureAwait(false);
            byte[] p500 = await PostFhirXmlAsync(http, "fhir/Bundle", b500, mode).ConfigureAwait(false);

            byte[] p5000 = await PostFhirXmlAsync(http, "fhir/Bundle", b5000, mode).ConfigureAwait(false);

            // Inspect every timed GET and echo shape independently of the generated model.
            DirectorySearchWire.Verify(g50, 50);
            DirectorySearchWire.Verify(g500, 500);
            DirectorySearchWire.Verify(g5000, 5_000);
            DirectorySearchWire.Verify(p50, 50);
            DirectorySearchWire.Verify(p500, 500);
            DirectorySearchWire.Verify(p5000, 5_000);

            FhirBundle? clientSync50 = await FetchWithClientAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=50", mode).ConfigureAwait(false);

            var parsedG50 = XmlSerializer.Deserialize<FhirBundle>(g50.AsSpan(), FhirDirectoryXmlContext.Default);
            var parsedG500 = XmlSerializer.Deserialize<FhirBundle>(g500.AsSpan(), FhirDirectoryXmlContext.Default);
            var parsedG5000 = XmlSerializer.Deserialize<FhirBundle>(g5000.AsSpan(), FhirDirectoryXmlContext.Default);
            var parsedP50 = XmlSerializer.Deserialize<FhirBundle>(p50.AsSpan(), FhirDirectoryXmlContext.Default);
            var parsedP500 = XmlSerializer.Deserialize<FhirBundle>(p500.AsSpan(), FhirDirectoryXmlContext.Default);

            if (parsedG50?.Entries?.Count != 50 ||
                parsedG500?.Entries?.Count != 500 ||
                parsedG5000?.Entries?.Count != 5_000 ||
                parsedP50?.Entries?.Count != 50 ||
                parsedP500?.Entries?.Count != 500 ||
                XmlSerializer.Deserialize<FhirBundle>(p5000.AsSpan(), FhirDirectoryXmlContext.Default)?.Entries?.Count != 5_000 ||
                clientSync50?.Entries?.Count != 50 || clientSync50.Total?.Value != 25)
            {
                throw new InvalidOperationException($"[fhir/{mode}] semantic verification failed.");
            }

            Console.WriteLine($"  [PASS] fhir-directory/{mode}: get-50 ({g50.Length:N0} B), get-500 ({g500.Length:N0} B), get-5000 ({g5000.Length:N0} B), post-50 ({p50.Length:N0} B), post-500 ({p500.Length:N0} B), post-5000 ({p5000.Length:N0} B), client-sync-50 OK");
        }
    }

    internal static async Task<List<E2eBenchmarkRow>> RunBenchmarksAsync(BenchmarkMetrics metrics)
    {
        var results = new List<E2eBenchmarkRow>();
        byte[] b50 = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(50), FhirDirectoryXmlContext.Default);
        byte[] b500 = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(500), FhirDirectoryXmlContext.Default);
        byte[] b5000 = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(5_000), FhirDirectoryXmlContext.Default);

        foreach (string mode in s_modes)
        {
            Console.WriteLine($"[fhir-directory] Benchmarking mode '{mode}'...");
            await using WebApplication app = await StartHostAsync(mode).ConfigureAwait(false);
            using HttpClient http = CreateHttpClient(app.Urls.Single());

            // Streaming GET (application/fhir+xml via PipeWriter)
            results.Add(await metrics.MeasureAsync("fhir-aspnetcore", "bundle-50", "GET", mode, 1, 0, 40, 200,
                () => SendGetDrainAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=50")).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("fhir-aspnetcore", "bundle-500", "GET", mode, 1, 0, 15, 60,
                () => SendGetDrainAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=500")).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("fhir-aspnetcore", "bundle-5000", "GET", mode, 1, 0, 3, 10,
                () => SendGetDrainAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=5000")).ConfigureAwait(false));

            // Streaming POST (application/fhir+xml via PipeReader)
            results.Add(await metrics.MeasureAsync("fhir-aspnetcore", "bundle-50", "POST", mode, 1, b50.Length, 30, 150,
                () => SendPostDrainAsync(http, "fhir/Bundle", b50)).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("fhir-aspnetcore", "bundle-500", "POST", mode, 1, b500.Length, 10, 40,
                () => SendPostDrainAsync(http, "fhir/Bundle", b500)).ConfigureAwait(false));
            results.Add(await metrics.MeasureAsync("fhir-aspnetcore", "bundle-5000", "POST", mode, 1, b5000.Length, 2, 6,
                () => SendPostDrainAsync(http, "fhir/Bundle", b5000)).ConfigureAwait(false));

            // End-to-end HttpClient directory sync (GET + deserialize into FhirBundle)
            results.Add(await metrics.MeasureAsync("fhir-httpclient", "sync-50", "GET+DESER", mode, 1, 0, 25, 100,
                async () =>
                {
                    FhirBundle? bundle = await FetchWithClientAsync(http, "fhir/Organization?_include=Organization:endpoint&_count=50", mode).ConfigureAwait(false);
                    if (bundle?.Entries?.Count != 50) throw new InvalidOperationException("Unexpected FHIR sync entry count.");
                    // GetFromXmlAsync exposes the model only. Preserve this workload without
                    // substituting fixture sizes or zero latency for unobserved response metrics.
                    return default;
                }, reportsTransportMetrics: false).ConfigureAwait(false));
        }

        return results;
    }

    private static async Task<FhirBundle?> FetchWithClientAsync(HttpClient http, string path, string mode)
    {
        if (string.Equals(mode, "native", StringComparison.Ordinal))
        {
            using HttpResponseMessage resp = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            MemoryStream ms = Interlocked.Exchange(ref s_reusableStream, null) ?? new MemoryStream(64 * 1024);
            try
            {
                ms.SetLength(0);
                ms.Position = 0;
                await stream.CopyToAsync(ms).ConfigureAwait(false);
                ms.Position = 0;
                using var xr = System.Xml.XmlReader.Create(ms, s_bclReaderSettings);
                return (FhirBundle?)s_bclBundle.Deserialize(xr);
            }
            finally
            {
                ms.SetLength(0);
                if (Interlocked.CompareExchange(ref s_reusableStream, ms, null) is not null)
                    ms.Dispose();
            }
        }
        if (string.Equals(mode, "stx-reflection", StringComparison.Ordinal))
        {
            return await http.GetFromXmlAsync<FhirBundle>(path, s_stxOptions).ConfigureAwait(false);
        }
        return await http.GetFromXmlAsync<FhirBundle>(path, FhirDirectoryXmlContext.Default).ConfigureAwait(false);
    }

    private static async Task<WebApplication> StartHostAsync(string mode)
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
            .AddApplicationPart(typeof(FhirDirectoryBenchmarkController).Assembly);
        switch (mode)
        {
            case "native":
                mvc.AddXmlSerializerFormatters();
                builder.Services.Configure<MvcOptions>(o =>
                {
                    foreach (var f in o.InputFormatters.OfType<XmlSerializerInputFormatter>())
                        f.SupportedMediaTypes.Add(FhirNamespaces.FhirXmlMediaType);
                    foreach (var f in o.OutputFormatters.OfType<XmlSerializerOutputFormatter>())
                        f.SupportedMediaTypes.Add(FhirNamespaces.FhirXmlMediaType);
                });
                break;
            case "stx-reflection":
                mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
                break;
            case "stx-sourcegen":
                mvc.AddSystemTextXmlFormatters(FhirDirectoryXmlContext.Default);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }

        WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync().ConfigureAwait(false);
        return app;
    }

    private static HttpClient CreateHttpClient(string baseAddress)
    {
        var handler = new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), MaxConnectionsPerServer = 32 };
        var client = new HttpClient(handler) { BaseAddress = new Uri(baseAddress), Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(FhirNamespaces.FhirXmlMediaType));
        return client;
    }

    private static async Task<byte[]> GetFhirXmlAsync(HttpClient client, string path, string mode)
    {
        using HttpResponseMessage resp = await client.GetAsync(path).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (!string.Equals(resp.Content.Headers.ContentType?.MediaType, FhirNamespaces.FhirXmlMediaType, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"[fhir/{mode}] Expected {FhirNamespaces.FhirXmlMediaType}, got '{resp.Content.Headers.ContentType}'.");
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    private static async Task<byte[]> PostFhirXmlAsync(HttpClient client, string path, byte[] payload, string mode)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(payload) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(FhirNamespaces.FhirXmlMediaType) { CharSet = "utf-8" };
        using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (!string.Equals(resp.Content.Headers.ContentType?.MediaType, FhirNamespaces.FhirXmlMediaType, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"[fhir/{mode}] Expected {FhirNamespaces.FhirXmlMediaType}, got '{resp.Content.Headers.ContentType}'.");
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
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

    private static async Task<(int ResponseBytes, double TtfbMs)> SendPostDrainAsync(HttpClient client, string path, byte[] payload)
    {
        long t0 = Stopwatch.GetTimestamp();
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(payload) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(FhirNamespaces.FhirXmlMediaType) { CharSet = "utf-8" };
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
