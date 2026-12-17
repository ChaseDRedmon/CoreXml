using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Text.Xml.Json.AspNetCore;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace System.Text.Xml.IntegrationBenchmarks;

internal static class FhirTranscodeBenchmarks
{
    private const string Xml = "application/fhir+xml";
    private const string Json = "application/fhir+json";
    private static readonly JsonSerializerOptions s_json = DirectoryJsonOptions.Create();

    internal static async Task<int> RunAsync(string[] args)
    {
        bool verify = args is [_, "--verify"];
        if (!verify && (args is not [_, "--csv", _, "--commit", _] || args[4].Length != 40 ||
                        !args[4].All(char.IsAsciiHexDigit) || File.Exists(args[2])))
        {
            Console.Error.WriteLine("Use --fhir-transcode --verify or --fhir-transcode --csv <new-file> --commit <40-hex>.");
            return 2;
        }

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.Protocols = HttpProtocols.Http2));
        await using WebApplication app = builder.Build();
        var inline = new FhirDirectoryBridge();
        app.MapPost("/inline", inline.TranscodeAsync);
        app.MapPost("/poco", HopAsync);
        await app.StartAsync().ConfigureAwait(false);
        // ByteArrayContent can wait for the upload before handing off the response.
        // Give both routes enough receive credit for the largest fixture response.
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            InitialHttp2StreamWindowSize = 2 * 1024 * 1024,
        })
        {
            BaseAddress = new Uri(app.Urls.Single()),
            Timeout = TimeSpan.FromSeconds(30),
        };

        var metrics = new BenchmarkMetrics();
        var results = new List<(int Trial, E2eBenchmarkRow Row)>();
        foreach (int count in new[] { 50, 500 })
        {
            FhirBundle bundle = FhirDirectoryFixtures.CreateDirectoryBundle(count);
            byte[] xml = XmlSerializer.SerializeToUtf8Bytes(bundle, FhirDirectoryXmlContext.Default);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(bundle, s_json);
            if (xml.Length > 2 * 1024 * 1024 || json.Length > 2 * 1024 * 1024)
                throw new InvalidOperationException("The fixture outgrew the HTTP/2 receive window.");
            foreach (bool fromXml in new[] { true, false })
            {
                string operation = fromXml ? "xml-to-json" : "json-to-xml";
                byte[] input = fromXml ? xml : json;
                byte[] expected = fromXml ? json : xml;
                var wire = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                foreach (string mode in new[] { "inline", "poco" })
                {
                    using HttpResponseMessage response = await PostAsync(client, mode, input, fromXml).ConfigureAwait(false);
                    byte[] actual = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    // JSON order/escapes are deterministic for these fixtures. XML may
                    // vary in prolog, whitespace, empty syntax and namespace declarations.
                    if (fromXml ? !expected.AsSpan().SequenceEqual(actual) : !Equivalent(expected, actual))
                        throw new InvalidDataException($"Preflight failed for {mode}/{count}/{operation}.");
                    wire.Add(mode, actual);
                    Console.WriteLine($"[fhir-json] Verified {mode}/{count}/{operation} ({input.Length} -> {actual.Length}).");
                }
                if (verify) continue;
                for (int trial = 1; trial <= 3; trial++)
                {
                    string[] order = trial == 2 ? ["poco", "inline"] : ["inline", "poco"];
                    foreach (string mode in order)
                    {
                        // In five fresh processes, 60 warmups left the first
                        // 50-entry trial well below subsequent throughput.
                        // Give both paths time to tier before each window.
                        E2eBenchmarkRow row = await metrics.MeasureAsync(
                            "fhir-transcode", $"bundle-{count}", operation, mode, 1, input.Length,
                            count == 50 ? 1_250 : 256, count == 50 ? 3_000 : 512,
                            () => ExchangeAsync(client, mode, input, fromXml, wire[mode])).ConfigureAwait(false);
                        results.Add((trial, row));
                        Console.WriteLine($"[fhir-json] Trial {trial} {mode}/{count}/{operation} {row.RequestsPerSecond:F1} req/s {row.AllocatedBytesPerReq:F0} B/req.");
                    }
                }
            }
        }
        await app.StopAsync().ConfigureAwait(false);
        if (!verify) WriteCsv(args[2], args[4], results);
        return 0;
    }

    private static async Task HopAsync(HttpContext context)
    {
        var input = context.Request.BodyReader;
        var output = context.Response.BodyWriter;
        var token = context.RequestAborted;
        FhirDirectoryXmlContext generated = FhirDirectoryXmlContext.Default;
        if (string.Equals(context.Request.ContentType, Xml, StringComparison.Ordinal))
        {
            context.Response.ContentType = Json + "; charset=utf-8; fhirVersion=4.0";
            var bundle = await XmlSerializer.DeserializeAsync<FhirBundle>(input, generated, token).ConfigureAwait(false);
            await JsonSerializer.SerializeAsync(output, bundle, s_json, token).ConfigureAwait(false);
        }
        else
        {
            context.Response.ContentType = Xml + "; charset=utf-8; fhirVersion=4.0";
            var bundle = await JsonSerializer.DeserializeAsync<FhirBundle>(input, s_json, token).ConfigureAwait(false);
            await XmlSerializer.SerializeAsync(output, bundle!, generated, token).ConfigureAwait(false);
        }
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string mode, byte[] input, bool fromXml)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, mode)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(input),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(fromXml ? Xml : Json);
        string target = fromXml ? Json : Xml;
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(target));
        HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || !string.Equals(response.Content.Headers.ContentType?.MediaType, target, StringComparison.Ordinal))
        {
            response.Dispose();
            throw new InvalidDataException($"Unexpected conversion status or media type for {mode}.");
        }
        return response;
    }

    private static async Task<(int, double)> ExchangeAsync(HttpClient client, string mode, byte[] input, bool fromXml, byte[] expected)
    {
        long start = Stopwatch.GetTimestamp();
        using HttpResponseMessage response = await PostAsync(client, mode, input, fromXml).ConfigureAwait(false);
        using Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            int offset = 0;
            double first = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (offset == 0) first = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (read > expected.Length - offset || !expected.AsSpan(offset, read).SequenceEqual(buffer.AsSpan(0, read)))
                    throw new InvalidDataException("Response changed during measurement.");
                offset += read;
            }
            if (offset != expected.Length) throw new InvalidDataException("Truncated response.");
            return (offset, first);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool Equivalent(byte[] expected, byte[] actual)
    {
        static XElement Normalize(XElement element) => new(element.Name,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.ToString(), StringComparer.Ordinal),
            element.Nodes().Select(n => n is XElement child ? Normalize(child) : n));
        return XNode.DeepEquals(Normalize(XElement.Parse(Encoding.UTF8.GetString(expected))),
            Normalize(XElement.Parse(Encoding.UTF8.GetString(actual))));
    }

    private static void WriteCsv(string path, string revision, List<(int Trial, E2eBenchmarkRow Row)> rows)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var output = new StreamWriter(stream);
        output.WriteLine("commit,runtime,trial,workload,operation,mode,request_bytes,response_bytes,requests,elapsed_s,requests_per_second,mib_per_second,mean_ms,p50_ms,p95_ms,p99_ms,first_read_p50_ms,managed_b_per_req,gen0_per_1k,gen1_per_1k,gen2_per_1k");
        foreach ((int trial, E2eBenchmarkRow r) in rows)
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{revision},{RuntimeInformation.FrameworkDescription},{trial},{r.Workload},{r.Operation},{r.Mode},{r.PayloadBytes},{r.ResponseBytes},{r.Requests},{r.ElapsedSeconds:F4},{r.RequestsPerSecond:F2},{r.MiBPerSecond:F2},{r.MeanMs:F4},{r.P50Ms:F4},{r.P95Ms:F4},{r.P99Ms:F4},{r.TtfbP50Ms:F4},{r.AllocatedBytesPerReq:F0},{r.Gen0Per1k:F2},{r.Gen1Per1k:F2},{r.Gen2Per1k:F2}"));
    }
}
