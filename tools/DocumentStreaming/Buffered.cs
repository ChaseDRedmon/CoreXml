using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Xml.DocumentBenchmarks;
using CoreWCF;
using CoreWCF.Channels;
using Microsoft.AspNetCore.WebUtilities;

namespace DocumentStreaming;

// Exercise the buffered ITI-41 request and ITI-43 reply from the companion
// benchmark. The producer owns a complete request or DTO at baseline.
internal static class Buffered
{
    private static readonly HttpClient s_client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    {
        Timeout = TimeSpan.FromSeconds(25),
    };

    internal static Task<WebApplication> StartAsync(Trial trial)
    {
        Case spec = trial.Spec;
        var warmup = Create(Case.Prefix);
        var actual = Create(spec.Size);
        return DocumentService.StartAsync(warmup, spec.Mode, mtom: true, Case.Limit,
            () => trial.Measuring ? actual : warmup, (app, binding) =>
            {
                trial.TransferMode = binding.Elements.Find<HttpTransportBindingElement>()!.TransferMode.ToString();
                trial.Encoder = binding.Elements.Find<MtomMessageEncodingBindingElement>() != null
                    ? "Mtom" : throw new InvalidDataException("Expected MTOM.");
                Host.Observe(app, trial);
            });

        Documents Create(int length) => new(length, 1, includeContent: !spec.Upload)
        {
            VerifyHash = false,
            Observe = bytes =>
            {
                ++trial.ServiceCalls;
                var endpoint = OperationContext.Current.EndpointDispatcher;
                string action = spec.Upload ? Xds.Put : Xds.Get;
                trial.Formatter = endpoint.DispatchRuntime.Operations.Single(o => string.Equals(o.Action, action, StringComparison.Ordinal))
                    .Formatter.GetType().FullName;
                if (spec.Upload)
                {
                    // Dispatch occurs only after materialization of the entire nested byte[].
                    trial.StreamType = bytes.GetType().FullName;
                    trial.Consumed(bytes.Length);
                    trial.Digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
                }
                else trial.Produced(bytes.Length);
            },
        };
    }

    internal static async Task RunAsync(Trial trial, string url)
    {
        Case spec = trial.Spec;
        trial.TransferMode = "HttpClient.ResponseHeadersRead";
        trial.Encoder = "Mtom";
        DocumentRequest request = Create(spec.Size);
        try
        {
            await SendAsync(Create(Case.Prefix));
            trial.Signals[Slot.Warmed] = 1;
            trial.Signals.Require(Slot.Armed);
            trial.Begin();
            await SendAsync(request);
        }
        finally
        {
            trial.Signals[Slot.Finished] = 1;
        }

        DocumentRequest Create(int size) => DocumentRequest.Create(new Uri(url),
            new Documents(size, 1, includeContent: spec.Upload), spec.Upload, mtom: true);

        async Task SendAsync(DocumentRequest input)
        {
            using var message = input.Message(chunked: false);
            if (spec.Upload) trial.Produced(trial.Length);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            CancellationToken token = timeout.Token;
            using var response = await s_client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using Stream body = await response.Content.ReadAsStreamAsync(token);
            if (spec.Upload)
            {
                await body.CopyToAsync(Stream.Null, token);
                return;
            }
            // The independent wire preflight checks Content-ID, XOP and hash.
            MediaTypeHeaderValue contentType = response.Content.Headers.ContentType!;
            string boundary = contentType.Parameters.Single(p => string.Equals(p.Name, "boundary", StringComparison.Ordinal)).Value!.Trim('"');
            var reader = new MultipartReader(boundary, body) { BodyLengthLimit = Case.Limit };
            var root = await reader.ReadNextSectionAsync(token) ?? throw new InvalidDataException("No root.");
            await root.Body.CopyToAsync(Stream.Null, token);
            var binary = await reader.ReadNextSectionAsync(token);
            if (binary is null || !string.Equals(binary.ContentType, "application/octet-stream", StringComparison.Ordinal)) throw new InvalidDataException("No document.");
            await trial.ReadAsync(binary.Body, token);
            if (await reader.ReadNextSectionAsync(token) != null) throw new InvalidDataException("Unexpected part.");
        }
    }
}
