using System.Net;
using System.Security.Cryptography;
using static MhdRetrieval.Profile;

namespace MhdRetrieval;

internal static class Retrieval
{
    internal static void Require(bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }

    internal static async Task<Attachment?> FindAsync(HttpClient client, bool generated, Document target,
        int expected, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Query);
        request.Headers.Accept.ParseAdd(Media);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        Require(response.StatusCode == HttpStatusCode.OK &&
            response.Content.Headers.ContentType?.MediaType == Media &&
            response.Content.Headers.ContentType.CharSet == "utf-8", "Metadata HTTP failure.");
        SearchResult result = await Metadata.BindAsync(response.Content, generated, token);
        Require(result.Kind?.Value == "searchset" && result.Total?.Value == expected.ToString() &&
            result.Entries.Count == expected && result.Link?.Relation?.Value == "self" &&
            result.Link.Url?.Value == new Uri(client.BaseAddress!, Query).AbsoluteUri, "Unexpected searchset.");
        var reference = result.Entries.Where(e => e.Search?.Mode?.Value == "match")
            .Select(e => e.Resource!.Document!)
            .SingleOrDefault(d => d.MasterIdentifier?.System?.Value == "urn:ietf:rfc:3986" &&
                d.MasterIdentifier.Value?.Value == target.Identifier && d.Status?.Value == "current" &&
                d.Subject?.Reference?.Value == Patient);
        if (expected == 0) return null;
        Require(reference?.Meta?.Profile?.Value == Minimal && reference.Id?.Value == target.Id &&
            reference.MasterIdentifier?.Type?.Coding?.System?.Value == Profile.Type &&
            reference.MasterIdentifier.Type.Coding.Code?.Value == "uniqueId", "Wrong search match.");
        Attachment attachment = reference!.Content.Select(c => c.Attachment!)
            .Single(a => a.MediaType?.Value == target.MediaType);
        // Restrict the synthetic test client to its exact loopback origin and route.
        Require(attachment.Url?.Value == new Uri(client.BaseAddress!, target.Path).AbsoluteUri, "Wrong attachment URL.");
        return attachment;
    }

    internal static async Task<object> GetAsync(HttpClient client, Responder server, Attachment found,
        Document doc, string scenario, CancellationToken token)
    {
        var address = new Uri(found.Url!.Value!, UriKind.Absolute);
        if (scenario == "unknown") address = new Uri(client.BaseAddress!, "/unknown");
        string accept = scenario == "unacceptable" ? "image/jpeg" : found.MediaType!.Value!;
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd(accept);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        int status = (int)response.StatusCode;
        int expected = scenario switch { "unknown" => 404, "gone" => 410, "unacceptable" => 406, _ => 200 };
        Require(status == expected && server.Retrievals == 1 &&
            server.Requested == address.PathAndQuery && server.Accepted == accept, "Document request mismatch.");
        string? type = response.Content.Headers.ContentType?.MediaType;
        long? declared = response.Content.Headers.ContentLength;
        bool chunked = response.Headers.TransferEncodingChunked == true;
        if (status != 200) return new { address, accept, status, type, declared, chunked, received = 0 };

        Require(type == doc.MediaType, "Wrong representation.");
        Require(scenario is "length" or "measure" ? declared == doc.Size && !chunked : declared == null && chunked,
            "Wrong document framing.");
        if (scenario != "measure") server.HeadersRead.SetResult();
        await using Stream stream = await response.Content.ReadAsStreamAsync(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] block = new byte[127];
        int received = 0;
        int reads = 0;
        int count;
        while ((count = await stream.ReadAsync(block.AsMemory(), token)) != 0)
        {
            ++reads;
            received += count;
            Require(received <= doc.Size, "Overlong document.");
            hash.AppendData(block, 0, count);
            if (scenario == "cancel" && received == 41)
            {
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
                ValueTask<int> pending = stream.ReadAsync(block.AsMemory(), cancel.Token);
                Require(!pending.IsCompleted, "Missing pending body read.");
                cancel.Cancel();
                try
                {
                    await pending;
                    throw new InvalidDataException("Canceled body read succeeded.");
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested && !token.IsCancellationRequested) { }
                await stream.DisposeAsync();
                response.Dispose();
                await server.Aborted.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
                Require(!stream.CanRead && received < doc.Size, "Partial response remained readable.");
                return new { address, accept, status, type, declared, chunked, received, reads, canceled = true };
            }
        }
        string digest = Convert.ToHexStringLower(hash.GetHashAndReset());
        Require(scenario != "cancel" && received == doc.Size && digest == doc.Sha256, "Document byte mismatch.");
        return new { address, accept, status, type, declared, chunked, received, reads, digest };
    }
}
