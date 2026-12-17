using System.Net;
using static MhdRetrieval.Profile;

namespace MhdRetrieval;

// One scenario per loopback host. Coordinate the document request on a separate
// control plane so receipt of response headers cannot depend on receiving content.
internal sealed class Responder(Document[] documents, string fixtures, string scenario)
{
    private readonly Dictionary<string, byte[]> _payloads = documents.ToDictionary(d => d.Id,
        d => File.ReadAllBytes(Path.Combine(fixtures, d.Id)), StringComparer.Ordinal);
    internal byte[] MetadataBytes { get; set; } = [];
    internal int Searches;
    internal int Retrievals;
    internal string? Requested;
    internal string? Accepted;
    internal readonly TaskCompletionSource HeadersRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource Aborted = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal async Task<WebApplication> StartAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.Run(ReplyAsync);
        await app.StartAsync(token);
        return app;
    }

    private async Task ReplyAsync(HttpContext context)
    {
        HttpRequest request = context.Request;
        HttpResponse response = context.Response;
        CancellationToken token = context.RequestAborted;
        if (!string.Equals(request.Method, "GET", StringComparison.Ordinal))
        {
            response.StatusCode = 405;
            return;
        }
        if (string.Equals(request.Path + request.QueryString, Query, StringComparison.Ordinal) &&
            string.Equals(request.Headers.Accept.ToString(), Media, StringComparison.Ordinal))
        {
            Interlocked.Increment(ref Searches);
            response.ContentType = Media + "; charset=utf-8";
            response.ContentLength = MetadataBytes.Length;
            await response.Body.WriteAsync(MetadataBytes, token);
            return;
        }
        Requested = request.Path + request.QueryString;
        Accepted = request.Headers.Accept.ToString();
        Interlocked.Increment(ref Retrievals);
        Document? doc = documents.SingleOrDefault(d => string.Equals(d.Path, Requested, StringComparison.Ordinal));
        if (doc is null || string.Equals(scenario, "gone", StringComparison.Ordinal) || !string.Equals(Accepted, doc.MediaType, StringComparison.Ordinal))
        {
            response.StatusCode = doc is null ? 404 : string.Equals(scenario, "gone", StringComparison.Ordinal) ? 410 : 406;
            await response.WriteAsync("Synthetic error body", token);
            return;
        }
        byte[] data = _payloads[doc.Id];
        response.ContentType = doc.MediaType;
        if (scenario is "length" or "measure") response.ContentLength = data.Length;
        if (string.Equals(scenario, "measure", StringComparison.Ordinal))
        {
            await response.Body.WriteAsync(data, token);
            return;
        }
        await response.StartAsync(token);
        await response.Body.FlushAsync(token);
        await HeadersRead.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        if (string.Equals(scenario, "cancel", StringComparison.Ordinal))
        {
            try
            {
                await response.Body.WriteAsync(data.AsMemory(0, 41), token);
                await response.Body.FlushAsync(token);
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                Aborted.TrySetException(new TimeoutException("Client did not close the partial response."));
            }
            catch (Exception e) when (token.IsCancellationRequested && e is OperationCanceledException or IOException)
            {
                Aborted.TrySetResult();
            }
            return;
        }
        for (int offset = 0; offset < data.Length; offset += 37)
        {
            await response.Body.WriteAsync(data.AsMemory(offset, Math.Min(37, data.Length - offset)), token);
            await response.Body.FlushAsync(token);
        }
    }
}
