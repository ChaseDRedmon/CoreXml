using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace System.Text.Xml.IntegrationBenchmarks;

internal static class ZstdDirectorySuite
{
    private static readonly int[] s_counts = [500, 5000, 50000];
    private static readonly string[] s_modes = ["live", "stream", "frames", "dcz", "trained", "identity"];
    private const string Header =
        "revision,runtime,trial,entries,mode,xml_bytes,wire_bytes,ratio,slab_bytes,dictionary_bytes," +
        "warmup_requests,requests,elapsed_ms,process_cpu_ms,ms_cpu_req,req_s,logical_mib_s,wire_mib_s," +
        "allocated_bytes,allocated_B_req,gen0,gen1,gen2,live_heap_bytes,peak_rss_kib,xml_sha256,wire_sha256,dictionary_sha256";

    internal static bool Enabled => true;

    internal static async Task<int> RunAsync(bool verify, string? csvPath, string revision)
    {
        bool validRevision = revision.Length == 40 && revision.All(char.IsAsciiHexDigitLower);
        bool invalidPath = csvPath is not null && (string.IsNullOrWhiteSpace(csvPath) ||
            Path.EndsInDirectorySeparator(csvPath) || File.Exists(csvPath) || Directory.Exists(csvPath) ||
            File.Exists(csvPath + ".sha256") || Directory.Exists(csvPath + ".sha256"));
        if (!verify && (invalidPath || (!validRevision && (csvPath is not null || !string.Equals(revision, "unknown", StringComparison.Ordinal)))))
        {
            Console.Error.WriteLine("Use a fresh CSV path and --commit with a full 40-character lowercase Git SHA.");
            return 2;
        }

        DirectoryInfo scratch = Directory.CreateTempSubdirectory("stx-synthetic-zstd-");
        try
        {
            var prepared = new List<Verified>();
            foreach (int count in s_counts)
                prepared.AddRange(await VerifyAsync(count, scratch.FullName));
            if (!verify)
            {
                var rows = new List<string> { Header };
                Console.WriteLine(Header);
                for (int trial = 1; trial <= 3; ++trial)
                {
                    foreach (int count in s_counts)
                    {
                        for (int i = 0; i < s_modes.Length; i++)
                        {
                            // Rotate the position of each mode across independent processes.
                            string mode = s_modes[(i + 2 * (trial - 1)) % s_modes.Length];
                            Verified spec = prepared.Single(x => x.Fixture.Count == count && string.Equals(x.Mode, mode, StringComparison.Ordinal));
                            string row = await RunIsolatedAsync(spec, revision, trial);
                            Console.WriteLine(row);
                            rows.Add(row);
                        }
                    }
                }
                if (csvPath is not null) Save(csvPath, rows);
            }
            Console.WriteLine("[e2e-verify] Zstandard directory ALL PASSED.");
            return 0;
        }
        finally
        {
            // This directory contains only synthetic fragment files created by this invocation.
            scratch.Delete(recursive: true);
        }
    }

    private static async Task<List<Verified>> VerifyAsync(int count, string directory)
    {
        (ZstdFixture fixture, byte[] expected) = ZstdFixture.Prepare(count, directory);
        var verified = new List<Verified>();
        foreach (string mode in s_modes)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await using var endpoint = await ZstdEndpoint.StartAsync(fixture, mode, timeout.Token);
            (int length, string digest) = await endpoint.VerifyAsync(expected, timeout.Token);
            verified.Add(new Verified(fixture, mode, length, digest));
            Console.WriteLine($"[PASS] zstd/{mode}/{count} xml={fixture.XmlBytes} wire={length} xml_sha256={fixture.XmlSha256} wire_sha256={digest}");
        }
        return verified;
    }

    private static async Task<string> RunIsolatedAsync(Verified spec, string revision, int trial)
    {
        string path = Environment.ProcessPath ?? throw new InvalidOperationException("Missing executable path.");
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);

        ZstdFixture fixture = spec.Fixture;
        start.ArgumentList.Add("--zstd-child");
        start.ArgumentList.Add(fixture.Path);
        start.ArgumentList.Add(fixture.Count.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(fixture.XmlBytes.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(fixture.XmlSha256);
        start.ArgumentList.Add(spec.Mode);
        start.ArgumentList.Add(spec.WireBytes.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add(spec.WireDigest);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot launch Kestrel worker.");
        Task<string> stdout = child.StandardOutput.ReadToEndAsync();
        Task<string> stderr = child.StandardError.ReadToEndAsync();
        await Task.WhenAll(stdout, stderr, child.WaitForExitAsync());
        string output = await stdout;
        if (child.ExitCode != 0) throw new InvalidOperationException($"Directory child failed. {await stderr} {output}");
        string data = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Single(line => line.StartsWith("ZSTD_RESULT=", StringComparison.Ordinal))["ZSTD_RESULT=".Length..];
        return string.Create(CultureInfo.InvariantCulture, $"{revision},{Environment.Version},{trial},{data}");
    }

    internal static async Task<int> RunChildAsync(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args.Length != 8 || !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || !s_counts.Contains(count) ||
            !long.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long logical) || logical <= 0 || !s_modes.Contains(args[5], StringComparer.Ordinal) ||
            !int.TryParse(args[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int wire) || wire <= 0) return 2;

        string mode = args[5];
        var fixture = new ZstdFixture(count, args[1], logical, args[4]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        CancellationToken token = timeout.Token;
        await using var endpoint = await ZstdEndpoint.StartAsync(fixture, mode, token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (await endpoint.DrainAsync(token, hash) != wire || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), args[7], StringComparison.Ordinal))
            throw new InvalidDataException("The isolated response differs from the verified wire bytes.");

        int minimum = count switch { 500 => 32, 5000 => 8, _ => 3 };
        int warmup = 0;
        long begin = Stopwatch.GetTimestamp();
        do
        {
            if (await endpoint.DrainAsync(token) != wire) throw new InvalidDataException("Warmup length changed.");
            warmup++;
        }
        while (warmup < minimum || Stopwatch.GetElapsedTime(begin).TotalMilliseconds < 500);

        using var process = Process.GetCurrentProcess();
        long heap = GC.GetTotalMemory(forceFullCollection: true);
        int g0 = GC.CollectionCount(0), g1 = GC.CollectionCount(1), g2 = GC.CollectionCount(2);
        TimeSpan cpuStart = process.TotalProcessorTime;
        long before = GC.GetTotalAllocatedBytes(precise: true);
        int requests = 0;
        long stamp = Stopwatch.GetTimestamp();
        TimeSpan elapsed;
        do
        {
            if (await endpoint.DrainAsync(token) != wire) throw new InvalidDataException("Timed length changed.");
            requests++;
            elapsed = Stopwatch.GetElapsedTime(stamp);
        }
        while (requests < minimum || elapsed.TotalSeconds < 2);

        long allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        process.Refresh();
        double cpu = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
        g0 = GC.CollectionCount(0) - g0;
        g1 = GC.CollectionCount(1) - g1;
        g2 = GC.CollectionCount(2) - g2;
        long peak = BenchmarkMetrics.ReadCurrentProcessPeakRssKiB();
        double rate = requests / elapsed.TotalSeconds;
        string data = $"{count},{mode},{logical},{wire},{(double)logical / wire:F6},{endpoint.SlabBytes},{endpoint.DictionaryBytes}," +
            $"{warmup},{requests},{elapsed.TotalMilliseconds:F3},{cpu:F3},{cpu / requests:F6},{rate:F3}," +
            $"{logical * rate / 1048576:F3},{wire * rate / 1048576:F3},{allocated},{(double)allocated / requests:F2}," +
            $"{g0},{g1},{g2},{heap},{peak},{fixture.XmlSha256},{args[7]},{endpoint.DictionaryHash}";
        Console.WriteLine("ZSTD_RESULT=" + data);
        return 0;
    }

    private static void Save(string path, List<string> rows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write)))
        {
            foreach (string row in rows) output.WriteLine(row);
        }
        using var file = File.OpenRead(path);
        string sha = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
        using var receipt = new StreamWriter(new FileStream(path + ".sha256", FileMode.CreateNew, FileAccess.Write));
        receipt.WriteLine($"{sha}  {Path.GetFileName(path)}");
    }

    private sealed record Verified(ZstdFixture Fixture, string Mode, int WireBytes, string WireDigest);
}
