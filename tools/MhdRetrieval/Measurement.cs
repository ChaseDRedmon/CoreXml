using System.Diagnostics;
using System.Text.Json;
using static MhdRetrieval.Retrieval;

namespace MhdRetrieval;

// One operation is a complete metadata GET, typed selection, second GET and
// incremental hash comparison. All documents are synthetic and preloaded.
internal static class Measurement
{
    private static readonly HttpClient s_client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    });

    internal static async Task RunAsync(string fixtures, string destination)
    {
        Document[] docs = JsonSerializer.Deserialize<Document[]>(File.ReadAllBytes("manifest.json"))!;
        Require(docs is [{ Id: "ccd" }, { Id: "pdf" }], "Unexpected manifest.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        CancellationToken token = timeout.Token;
        var server = new Responder(docs, fixtures, "measure");
        await using var app = await server.StartAsync(token);
        string origin = app.Urls.Single();
        var baseAddress = new Uri(origin);
        server.MetadataBytes = Metadata.Literal(origin);
        Metadata.Inspect(server.MetadataBytes, origin, docs);
        using var output = new StreamWriter(new FileStream(destination, FileMode.CreateNew, FileAccess.Write));
        output.WriteLine("runtime,trial,mode,document,metadata_bytes,document_bytes,warmups,operations,elapsed_ms,allocated_bytes,gen0,gen1,gen2");
        const int Warm = 512;
        const int Count = 4096;
        for (int trial = 1; trial <= 3; trial++)
        {
            foreach (Document doc in docs)
            {
                foreach (bool generated in new[] { trial == 2, trial != 2 })
                {
                    string mode = generated ? "generated" : "reflection";
                    for (int i = 0; i < Warm; i++) await FetchAsync(doc, generated);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
                    long before = GC.GetTotalAllocatedBytes(precise: true);
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < Count; i++) await FetchAsync(doc, generated);
                    double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    long bytes = GC.GetTotalAllocatedBytes(precise: true) - before;
                    int gen0 = GC.CollectionCount(0) - g0;
                    int gen1 = GC.CollectionCount(1) - g1;
                    int gen2 = GC.CollectionCount(2) - g2;
                    output.WriteLine(FormattableString.Invariant(
                        $"{Environment.Version},{trial},{mode},{doc.Id},{server.MetadataBytes.Length},{doc.Size},{Warm},{Count},{ms:F4},{bytes},{gen0},{gen1},{gen2}"));
                }
            }
        }
        await app.StopAsync(token);

        async Task FetchAsync(Document target, bool generated)
        {
            server.Searches = server.Retrievals = 0;
            Attachment found = await FindAsync(s_client, baseAddress, generated, target, docs.Length, token)
                ?? throw new InvalidDataException("No matching document.");
            await GetAsync(s_client, baseAddress, server, found, target, "measure", token);
            Require(server.Searches == 1 && server.Retrievals == 1, "Unexpected HTTP request count.");
        }
    }
}
