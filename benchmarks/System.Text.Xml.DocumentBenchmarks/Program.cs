using System.Net;
using System.Runtime.InteropServices;

namespace System.Text.Xml.DocumentBenchmarks;

internal static class Program
{
    internal static readonly string[] Modes = ["stock", "reflection", "generated"];

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--measure", "1" or "2" or "3"] or ["--case", _, _, _, _])
            return await TransportCost.RunAsync(args);
        if (args is not ["--verify", string directory] || Directory.Exists(directory) || File.Exists(directory))
        {
            Console.Error.WriteLine("Use --verify <new-directory>, --measure 1|2|3 or --case MODE BINDING TRANSACTION BYTES.");
            return 2;
        }
        Directory.CreateDirectory(directory);
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} CoreWCF {typeof(global::CoreWCF.BasicHttpBinding).Assembly.GetName().Version}");
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(40) };
        foreach (string mode in Modes)
        {
            await VerifyAsync(client, directory, mode, new Documents(1 << 20, 1), mtom: true, chunked: false);
            await VerifyAsync(client, directory, mode, new Documents(1 << 16, 1), mtom: true, chunked: false);
            await VerifyAsync(client, directory, mode, new Documents(64, 1), mtom: true, chunked: false);
            await VerifyAsync(client, directory, mode, new Documents(1 << 16, 2), mtom: true, chunked: true);
            await VerifyAsync(client, directory, mode, new Documents(1 << 20, 1), mtom: false, chunked: false);
            await VerifyAsync(client, directory, mode, new Documents(1 << 16, 1), mtom: false, chunked: false);
        }
        HttpStatusCode? reference = null;
        foreach (string mode in Modes)
        {
            var docs = new Documents(1 << 20, 1);
            await using var host = await DocumentService.StartAsync(docs, mode, mtom: true, limit: 32768);
            var request = DocumentRequest.Create(new Uri(new Uri(host.Urls.Single()), mode), docs, submit: true, mtom: true);
            using var message = request.Message(chunked: false);
            using var response = await client.SendAsync(message);
            Console.WriteLine($"Quota {mode} {response.StatusCode} {docs.Invocations} calls");
            Xds.Check(response.StatusCode is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest &&
                docs.Invocations == 0, "Quota did not reject before invoking the operation.");
            reference ??= response.StatusCode;
            Xds.Check(response.StatusCode == reference, "Quota failure differs from stock.");
            await host.StopAsync();
        }
        return 0;
    }

    private static async Task VerifyAsync(HttpClient client, string output, string mode, Documents docs, bool mtom, bool chunked)
    {
        await using var host = await DocumentService.StartAsync(docs, mode, mtom);
        var endpoint = new Uri(new Uri(host.Urls.Single()), mode);
        foreach (bool submit in new[] { false, true })
        {
            string label = $"{mode}-{(mtom ? "mtom" : "text")}-{docs.Size}-{docs.Count}-{(submit ? "iti41" : "iti43")}";
            string path = Path.Combine(output, label);
            var source = DocumentRequest.Create(endpoint, docs, submit, mtom);
            int before = docs.Invocations;
            using var capture = new MemoryStream();
            docs.Capture = capture;
            using var request = source.Message(chunked);
            using HttpResponseMessage reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            long? responseLength = reply.Content.Headers.ContentLength;
            byte[] response = await reply.Content.ReadAsByteArrayAsync();
            Console.WriteLine($"{label} {reply.StatusCode} {source.Bytes.Length} -> {response.Length} bytes");
            Xds.Check(reply.StatusCode == HttpStatusCode.OK && docs.Invocations == before + 1, "Expected a single successful dispatch.");
            docs.Capture = null;
            Xds.Check(docs.Chunked == chunked && (chunked ? docs.ReceivedLength == null : docs.ReceivedLength == source.Bytes.Length),
                "Expected request transfer mode was not observed.");
            byte[] received = capture.ToArray();
            Xds.Check(received.AsSpan().SequenceEqual(source.Bytes), "Server received a different request entity.");
            await WireOracle.VerifyAsync(path + "-request", source, false, docs, mtom, docs.ReceivedContentType!,
                docs.Chunked ? "chunked" : "length", docs.ReceivedLength, received);
            await WireOracle.VerifyAsync(path + "-response", source, true, docs, mtom, reply.Content.Headers.ContentType!.ToString(),
                reply.Headers.TransferEncodingChunked == true ? "chunked" : responseLength.HasValue ? "length" : "close",
                responseLength, response);
        }
        await host.StopAsync();
    }
}
