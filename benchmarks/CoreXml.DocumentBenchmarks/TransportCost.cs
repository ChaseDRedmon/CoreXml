using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace CoreXml.DocumentBenchmarks;

internal static class TransportCost
{
    private const int Warmup = 24;

    internal static async Task<int> RunAsync(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
        Console.WriteLine("trial,runtime,mode,encoding,transaction,bytes,operations,request_bytes,response_bytes,allocated_B_op,gen0,gen1,gen2,elapsed_ms,cpu_ms,requests_sec");
        if (args is ["--case", var mode, "mtom" or "text", "iti41" or "iti43", "65536" or "1048576"] &&
            Program.Modes.Contains(mode, StringComparer.Ordinal))
        {
            await ExerciseAsync(client, 0, mode, string.Equals(args[2], "mtom", StringComparison.Ordinal), string.Equals(args[3], "iti41", StringComparison.Ordinal), int.Parse(args[4], CultureInfo.InvariantCulture));
            return 0;
        }
        if (!string.Equals(args[0], "--measure", StringComparison.Ordinal)) return 2;

        int trial = int.Parse(args[1], CultureInfo.InvariantCulture);
        for (int i = 0; i < Program.Modes.Length; i++)
        {
            string current = Program.Modes[(i + trial - 1) % Program.Modes.Length];
            foreach (bool mtom in trial == 2 ? new[] { false, true } : new[] { true, false })
            foreach (int size in new[] { 65536, 1048576 })
            foreach (bool submit in new[] { false, true })
                await ExerciseAsync(client, trial, current, mtom, submit, size);
        }
        return 0;
    }

    private static async Task ExerciseAsync(HttpClient client, int trial, string mode, bool mtom, bool submit, int size)
    {
        var docs = new Documents(size, 1) { VerifyHash = false };
        await using var host = await DocumentService.StartAsync(docs, mode, mtom);
        var endpoint = new Uri(new Uri(host.Urls.Single()), mode);
        DocumentRequest source = DocumentRequest.Create(endpoint, docs, submit, mtom);
        int count = size == 65536 ? 96 : 32;
        byte[] buffer = new byte[16 * 1024];
        // The client sends one request at a time. The request body is immutable from
        // SendAsync until response disposal. Only the fixed-width ID changes per call.
        int offset = source.Bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(source.Id));
        Xds.Check(offset >= 0, "MessageID missing from request.");
        byte[][] ids = Enumerable.Range(0, count + Warmup)
            .Select(_ => Encoding.ASCII.GetBytes("urn:uuid:" + Guid.NewGuid().ToString("D"))).ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using Process process = Process.GetCurrentProcess();
        string media = mtom ? "multipart/related" : Xds.Media;
        for (int i = 0; i < Warmup; i++) await SendAsync(i);
        Xds.Check(docs.Invocations == Warmup, "Unexpected warmup dispatch count.");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        TimeSpan cpu = process.TotalProcessorTime;
        long allocations = GC.GetTotalAllocatedBytes(precise: true);
        long start = Stopwatch.GetTimestamp();
        long received = 0;
        for (int i = 0; i < count; i++) received += await SendAsync(i + Warmup);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocations;
        cpu = process.TotalProcessorTime - cpu;
        gen0 = GC.CollectionCount(0) - gen0;
        gen1 = GC.CollectionCount(1) - gen1;
        gen2 = GC.CollectionCount(2) - gen2;
        Xds.Check(docs.Invocations == count + Warmup, "Unexpected dispatch count.");
        Console.WriteLine($"{trial},{Environment.Version},{mode},{(mtom ? "mtom" : "text")},{(submit ? "iti41" : "iti43")},{size},{count},{source.Bytes.Length},{received / (double)count:F2},{allocated / (double)count:F2},{gen0},{gen1},{gen2},{elapsed.TotalMilliseconds:F3},{cpu.TotalMilliseconds:F3},{count / elapsed.TotalSeconds:F2}");
        await host.StopAsync();

        async Task<long> SendAsync(int index)
        {
            ids[index].CopyTo(source.Bytes, offset);
            using var message = source.Message(chunked: false);
            using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            Xds.Check(response.StatusCode == System.Net.HttpStatusCode.OK &&
                string.Equals(response.Content.Headers.ContentType?.MediaType, media, StringComparison.OrdinalIgnoreCase),
                "Unexpected HTTP response.");
            await using Stream body = await response.Content.ReadAsStreamAsync(timeout.Token);
            long length = 0;
            int n;
            while ((n = await body.ReadAsync(buffer.AsMemory(), timeout.Token)) != 0) length += n;
            Xds.Check(length > (submit ? 0 : size), "Response too small.");
            return length;
        }
    }
}
