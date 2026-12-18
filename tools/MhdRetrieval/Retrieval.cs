using System.Globalization;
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

    internal static async Task<Attachment?> FindAsync(HttpClient client, Uri baseAddress, bool generated, Document target,
        int expected, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseAddress, Query));
        request.Headers.Accept.ParseAdd(Media);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        Require(response.StatusCode == HttpStatusCode.OK &&
            string.Equals(response.Content.Headers.ContentType?.MediaType, Media, StringComparison.Ordinal) &&
            string.Equals(response.Content.Headers.ContentType?.CharSet, "utf-8", StringComparison.Ordinal), "Metadata HTTP failure.");
        SearchResult result = await Metadata.BindAsync(response.Content, generated, token);
        Require(string.Equals(result.Kind?.Value, "searchset", StringComparison.Ordinal) &&
            string.Equals(result.Total?.Value, expected.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
            result.Entries.Count == expected &&
            string.Equals(result.Link?.Relation?.Value, "self", StringComparison.Ordinal) &&
            string.Equals(result.Link?.Url?.Value, new Uri(baseAddress, Query).AbsoluteUri, StringComparison.Ordinal), "Unexpected searchset.");
        var reference = result.Entries.Where(e => string.Equals(e.Search?.Mode?.Value, "match", StringComparison.Ordinal))
            .Select(e => e.Resource!.Document!)
            .SingleOrDefault(d => string.Equals(d.MasterIdentifier?.System?.Value, "urn:ietf:rfc:3986", StringComparison.Ordinal) &&
                string.Equals(d.MasterIdentifier?.Value?.Value, target.Identifier, StringComparison.Ordinal) &&
                string.Equals(d.Status?.Value, "current", StringComparison.Ordinal) &&
                string.Equals(d.Subject?.Reference?.Value, Patient, StringComparison.Ordinal));
        if (expected == 0) return null;
        Require(string.Equals(reference?.Meta?.Profile?.Value, Minimal, StringComparison.Ordinal) &&
            string.Equals(reference?.Id?.Value, target.Id, StringComparison.Ordinal) &&
            string.Equals(reference?.MasterIdentifier?.Type?.Coding?.System?.Value, Profile.Type, StringComparison.Ordinal) &&
            string.Equals(reference?.MasterIdentifier?.Type?.Coding?.Code?.Value, "uniqueId", StringComparison.Ordinal), "Wrong search match.");
        Attachment attachment = reference!.Content.Select(c => c.Attachment!)
            .Single(a => string.Equals(a.MediaType?.Value, target.MediaType, StringComparison.Ordinal));
        // Restrict the synthetic test client to its exact loopback origin and route.
        Require(string.Equals(attachment.Url?.Value, new Uri(baseAddress, target.Path).AbsoluteUri, StringComparison.Ordinal), "Wrong attachment URL.");
        return attachment;
    }

    internal static async Task<object> GetAsync(HttpClient client, Uri baseAddress, Responder server, Attachment found,
        Document doc, string scenario, CancellationToken token)
    {
        var address = new Uri(found.Url!.Value!, UriKind.Absolute);
        if (string.Equals(scenario, "unknown", StringComparison.Ordinal)) address = new Uri(baseAddress, "/unknown");
        string accept = string.Equals(scenario, "unacceptable", StringComparison.Ordinal) ? "image/jpeg" : found.MediaType!.Value!;
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd(accept);
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        int status = (int)response.StatusCode;
        int expected = scenario switch { "unknown" => 404, "gone" => 410, "unacceptable" => 406, _ => 200 };
        Require(status == expected && server.Retrievals == 1 &&
            string.Equals(server.Requested, address.PathAndQuery, StringComparison.Ordinal) &&
            string.Equals(server.Accepted, accept, StringComparison.Ordinal), "Document request mismatch.");
        string? type = response.Content.Headers.ContentType?.MediaType;
        long? declared = response.Content.Headers.ContentLength;
        bool chunked = response.Headers.TransferEncodingChunked == true;
        if (status != 200) return new { address, accept, status, type, declared, chunked, received = 0 };

        Require(string.Equals(type, doc.MediaType, StringComparison.Ordinal), "Wrong representation.");
        Require(scenario is "length" or "measure" ? declared == doc.Size && !chunked : declared == null && chunked,
            "Wrong document framing.");
        if (!string.Equals(scenario, "measure", StringComparison.Ordinal)) server.HeadersRead.SetResult();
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
            if (string.Equals(scenario, "cancel", StringComparison.Ordinal) && received == 41)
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
        Require(!string.Equals(scenario, "cancel", StringComparison.Ordinal) && received == doc.Size && string.Equals(digest, doc.Sha256, StringComparison.Ordinal), "Document byte mismatch.");
        return new { address, accept, status, type, declared, chunked, received, reads, digest };
    }
}
