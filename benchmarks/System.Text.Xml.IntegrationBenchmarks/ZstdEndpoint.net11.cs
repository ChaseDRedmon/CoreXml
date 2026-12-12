using System.IO.Compression;
using System.IO.Pipelines;
using System.Net;
using System.Security.Cryptography;
using System.Text.Xml.Compression;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace System.Text.Xml.IntegrationBenchmarks;

internal sealed class ZstdEndpoint : IAsyncDisposable
{
    private const string PrivateId = "X-Synthetic-Dictionary";
    private readonly string _mode;
    private readonly WebApplication _application;
    private readonly HttpClient _client;
    private readonly FhirBundle? _bundle;
    private readonly ZstdXmlDirectoryStore<int>? _store;
    private readonly ZstdXmlDictionary? _dictionary;
    private readonly byte[] _buffer = new byte[64 * 1024];

    private ZstdEndpoint(ZstdFixture fixture, string mode)
    {
        _mode = mode;
        _dictionary = ZstdFixture.DictionaryFor(mode);
        if (mode is "live" or "stream") _bundle = FhirDirectoryFixtures.CreateDirectoryBundle(fixture.Count);
        else _store = fixture.Load(_dictionary);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddResponseCompression(o =>
        {
            o.Providers.Add<ZstandardCompressionProvider>();
            o.MimeTypes = [FhirNamespaces.FhirXmlMediaType];
        });
        _application = builder.Build();
        _application.UseResponseCompression();
        _application.Run(ServeAsync);
        _client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = false,
            UseProxy = false,
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal long SlabBytes => _store?.SlabBytes ?? 0;
    internal int DictionaryBytes => _dictionary?.Length ?? 0;
    internal string DictionaryHash => _dictionary is null ? "" : Convert.ToHexString(SHA256.HashData(_dictionary.Export()));

    internal static async Task<ZstdEndpoint> StartAsync(ZstdFixture fixture, string mode, CancellationToken token)
    {
        var endpoint = new ZstdEndpoint(fixture, mode);
        try
        {
            await endpoint._application.StartAsync(token);
            endpoint._client.BaseAddress = new Uri(endpoint._application.Urls.Single());
            return endpoint;
        }
        catch
        {
            await endpoint.DisposeAsync();
            throw;
        }
    }

    private async Task ServeAsync(HttpContext context)
    {
        HttpRequest request = context.Request;
        HttpResponse response = context.Response;
        CancellationToken token = context.RequestAborted;
        response.ContentType = FhirNamespaces.FhirXmlMediaType;
        if (request.Path == "/middleware")
        {
            await response.WriteAsync("compression control", token);
            return;
        }
        if (request.Path != "/directory")
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        switch (_mode)
        {
            case "live":
                await XmlSerializer.SerializeAsync(response.BodyWriter, _bundle!, FhirDirectoryXmlContext.Default, token);
                break;
            case "stream":
                response.Headers.ContentEncoding = "zstd";
                response.Headers.Vary = "Accept-Encoding";
                await using (var writer = new ZstandardPipeWriter(response.BodyWriter))
                    await writer.SerializeAsync(_bundle!, FhirDirectoryXmlContext.Default, token);
                break;
            case "trained":
                // Private peer agreement. No standards-based HTTP content coding
                // identifies a prearranged trained Zstandard dictionary here.
                if (!string.Equals(request.Headers[PrivateId].ToString(), _dictionary!.Id, StringComparison.Ordinal))
                {
                    response.StatusCode = StatusCodes.Status406NotAcceptable;
                    return;
                }
                response.ContentType = "application/zstd";
                response.Headers[PrivateId] = _dictionary.Id;
                response.Headers.CacheControl = "no-store";
                response.ContentLength = _store!.CompressedBytes;
                await _store.WriteConcatenatedFramesAsync(response.BodyWriter, token);
                break;
            default:
                // Synthetic, loopback-only, controlled peers. Tests supply
                // no browser origin and no sensitive data.
                bool sent = await _store!.TryWriteHttpAsync(response.BodyWriter,
                    request.Headers.AcceptEncoding.ToString(), request.Headers["Available-Dictionary"].ToString(),
                    allowDictionary: true,
                    (coding, vary) =>
                    {
                        // Whole snapshots know both lengths before the first write.
                        // A filtered selection would need a different calculation.
                        response.ContentLength = coding is null ? _store.XmlBytes : _store.CompressedBytes;
                        if (coding is not null) response.Headers.ContentEncoding = coding;
                        response.Headers.Append("Vary", vary);
                    }, token);
                if (!sent) response.StatusCode = StatusCodes.Status406NotAcceptable;
                break;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/directory");
        string accept = _mode switch
        {
            "stream" or "frames" => "zstd",
            "dcz" => "dcz, zstd",
            _ => "identity",
        };
        request.Headers.Add("Accept-Encoding", accept);
        if (_dictionary?.AvailableDictionary is { } header)
            request.Headers.Add("Available-Dictionary", header);
        if (_dictionary?.Id is { } id) request.Headers.Add(PrivateId, id);
        HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        try
        {
            response.EnsureSuccessStatusCode();
            string? expected = _mode switch { "stream" or "frames" => "zstd", "dcz" => "dcz", _ => null };
            string mediaType = _mode == "trained" ? "application/zstd" : FhirNamespaces.FhirXmlMediaType;
            if (response.Content.Headers.ContentEncoding.SingleOrDefault() != expected ||
                response.Content.Headers.ContentType?.MediaType != mediaType)
                throw new InvalidDataException($"Unexpected representation for {_mode}.");
            if (_store is not null &&
                (response.Content.Headers.ContentLength != (_mode == "identity" ? _store.XmlBytes : _store.CompressedBytes) ||
                 response.Headers.TransferEncodingChunked == true))
                throw new InvalidDataException($"Unexpected snapshot length or framing for {_mode}.");
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    internal async Task<(int Length, string Digest)> VerifyAsync(byte[] expected, CancellationToken token)
    {
        // These buffers are confined to the parent correctness pass.
        using HttpResponseMessage response = await SendAsync(token);
        if (_mode is "dcz" or "frames" or "identity")
        {
            if (!response.Headers.Vary.Contains("Accept-Encoding", StringComparer.OrdinalIgnoreCase) ||
                (_mode == "dcz" && !response.Headers.Vary.Contains("Available-Dictionary", StringComparer.OrdinalIgnoreCase)))
                throw new InvalidDataException("Missing cache variation.");
        }
        if (_mode == "trained" && response.Headers.GetValues(PrivateId).Single() != _dictionary!.Id)
            throw new InvalidDataException("Unexpected dictionary ID.");

        byte[] wire = await response.Content.ReadAsByteArrayAsync(token);
        if (_store is not null && _mode is not "identity")
        {
            // A successful decode alone would not distinguish frame copying
            // from an unintended middleware recompression of identity bytes.
            using var direct = new MemoryStream();
            PipeWriter writer = PipeWriter.Create(direct, new StreamPipeWriterOptions(leaveOpen: true));
            await _store.WriteConcatenatedFramesAsync(writer, token);
            await writer.CompleteAsync();
            if (wire.LongLength != _store.CompressedBytes ||
                !wire.AsSpan().SequenceEqual(direct.GetBuffer().AsSpan(0, checked((int)direct.Length))))
                throw new InvalidDataException("Kestrel changed the stored frames.");
        }
        if (_mode is "live" or "identity")
        {
            if (!expected.AsSpan().SequenceEqual(wire)) throw new InvalidDataException("Different plain XML bytes.");
        }
        else
        {
            if (_mode == "dcz")
            {
                byte[] magic = [0x5e, 0x2a, 0x4d, 0x18, 0x20, 0x00, 0x00, 0x00];
                if (wire.Length < 40 || !wire.AsSpan(0, 8).SequenceEqual(magic) ||
                    Convert.ToHexString(wire.AsSpan(8, 32)) != DictionaryHash)
                    throw new InvalidDataException("Invalid dcz header.");
            }
            using ZstandardDictionary? dictionary = _dictionary is null ? null : ZstandardDictionary.Create(_dictionary.Export());
            var options = new ZstandardDecompressionOptions { MaxWindowLog2 = 23 };
            if (dictionary is not null) options.Dictionary = dictionary;
            using var decode = new ZstandardStream(new MemoryStream(wire), options);
            int position = 0;
            int length;
            while ((length = decode.Read(_buffer)) > 0)
            {
                if (length > expected.Length - position || !expected.AsSpan(position, length).SequenceEqual(_buffer.AsSpan(0, length)))
                    throw new InvalidDataException($"Different XML in {_mode} at block {position}.");
                position += length;
            }
            if (position != expected.Length) throw new InvalidDataException("Short logical response.");
        }
        if (_mode == "frames")
        {
            using var test = new HttpRequestMessage(HttpMethod.Get, "/middleware");
            test.Headers.Add("Accept-Encoding", "zstd");
            using var control = await _client.SendAsync(test, token);
            control.EnsureSuccessStatusCode();
            if (control.Content.Headers.ContentEncoding.Single() != "zstd")
                throw new InvalidDataException("Zstandard middleware was not active.");
            using var decoder = new ZstandardStream(await control.Content.ReadAsStreamAsync(token), CompressionMode.Decompress);
            using var text = new StreamReader(decoder);
            if (await text.ReadToEndAsync(token) != "compression control") throw new InvalidDataException("Middleware control failed.");
        }
        if (_mode is "dcz" or "trained")
        {
            using var invalid = new HttpRequestMessage(HttpMethod.Get, "/directory");
            invalid.Headers.Add("Accept-Encoding", "dcz, identity;q=0");
            invalid.Headers.Add("Available-Dictionary", ":" + Convert.ToBase64String(new byte[32]) + ":");
            using var denied = await _client.SendAsync(invalid, token);
            if (denied.StatusCode != HttpStatusCode.NotAcceptable || (await denied.Content.ReadAsByteArrayAsync(token)).Length != 0)
                throw new InvalidDataException("Unnegotiated dictionary accepted.");
        }
        return (wire.Length, Convert.ToHexString(SHA256.HashData(wire)));
    }

    internal async Task<int> DrainAsync(CancellationToken token, IncrementalHash? witness = null)
    {
        using HttpResponseMessage response = await SendAsync(token);
        await using Stream stream = await response.Content.ReadAsStreamAsync(token);
        int count = 0;
        int length;
        while ((length = await stream.ReadAsync(_buffer, token)) != 0)
        {
            witness?.AppendData(_buffer, 0, length);
            count = checked(count + length);
        }
        return count;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        try { await _application.DisposeAsync(); }
        finally { _store?.Dispose(); }
    }
}
