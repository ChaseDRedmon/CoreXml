using System.Text.Json;
using MhdRetrieval;
using static MhdRetrieval.Retrieval;

if (args is ["--measure", string directory, string csv])
{
    await Measurement.RunAsync(directory, csv);
    return;
}
if (args.Length != 2) throw new ArgumentException("Supply the prepared fixtures and a new output directory.");
string fixtures = Path.GetFullPath(args[0]);
string output = Path.GetFullPath(args[1]);
if (Directory.Exists(output)) throw new IOException("Use a new output directory.");
Directory.CreateDirectory(output);
var docs = JsonSerializer.Deserialize<Document[]>(File.ReadAllBytes("manifest.json"))!;
Require(docs is [{ Id: "ccd" }, { Id: "pdf" }], "Unexpected manifest.");
using var evidence = new StreamWriter(Path.Combine(output, "results.ndjson")) { AutoFlush = true };
int cases = 0;
foreach (bool generated in new[] { false, true })
{
    foreach (bool literal in new[] { true, false })
    {
        foreach (Document doc in docs)
            foreach (string scenario in new[] { "length", "chunked", "cancel" })
                await RunAsync(generated, literal, doc, scenario);
    }
    foreach (string scenario in new[] { "empty", "unknown", "gone", "unacceptable" })
        await RunAsync(generated, false, docs[0], scenario);
}
Require(cases == 32, "Incomplete cases.");
Console.WriteLine($"PASS {cases} ITI-67/68 cases on {Environment.Version}");

async Task RunAsync(bool generated, bool literal, Document doc, string scenario)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    CancellationToken token = timeout.Token;
    var server = new Responder(docs, fixtures, scenario);
    await using var app = await server.StartAsync(token);
    string origin = app.Urls.Single();
    Document[] order = string.Equals(scenario, "empty", StringComparison.Ordinal) ? [] : literal ? docs : [.. docs.Reverse()];
    byte[] metadata = literal ? Metadata.Literal(origin) : await Metadata.EmitAsync(origin, order, generated);
    Metadata.Inspect(metadata, origin, order);
    string mode = generated ? "generated" : "reflection";
    string source = literal ? "literal" : "emitted";
    string file = $"{mode}-{source}-{doc.Id}-{scenario}.xml";
    File.WriteAllBytes(Path.Combine(output, file), metadata);
    server.MetadataBytes = metadata;
    var baseAddress = new Uri(origin);
    Attachment? found = await FindAsync(s_client, baseAddress, generated, doc, order.Length, token);
    Require(server.Searches == 1 && (found is null) == string.Equals(scenario, "empty", StringComparison.Ordinal), "Search count or result mismatch.");
    object? retrieval = found is null ? null : await GetAsync(s_client, baseAddress, server, found, doc, scenario, token);
    Require(server.Retrievals == (found is null ? 0 : 1), "Unexpected retrieval count.");
    await app.StopAsync(token);
    evidence.WriteLine(JsonSerializer.Serialize(new
    {
        runtime = Environment.Version.ToString(), mode, source, scenario, file, doc.Identifier,
        search = origin + Profile.Query, accept = Profile.Media, status = 200,
        contentType = Profile.Media + "; charset=utf-8", bytes = metadata.Length,
        server.Retrievals, retrieval,
    }));
    ++cases;
}

internal static partial class Program
{
    private static readonly HttpClient s_client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        MaxResponseDrainSize = 0,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    });
}
