using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace System.Text.Xml.IntegrationBenchmarks;

internal sealed record E2eBenchmarkRow(
    string Suite,
    string Workload,
    string Operation,
    string Mode,
    int Concurrency,
    int PayloadBytes,
    int? ResponseBytes,
    int Requests,
    double ElapsedSeconds,
    double RequestsPerSecond,
    double? MiBPerSecond,
    double MeanMs,
    double P50Ms,
    double P95Ms,
    double P99Ms,
    double? TtfbP50Ms,
    double AllocatedBytesPerReq,
    double Gen0Per1k,
    double Gen1Per1k,
    double Gen2Per1k,
    long PeakRssKiB);

internal static class BenchmarkMetrics
{
    internal static async Task<E2eBenchmarkRow> MeasureAsync(
        string suite,
        string workload,
        string operation,
        string mode,
        int concurrency,
        int requestBytes,
        int warmupCount,
        int measureCount,
        Func<Task<(int ResponseBytes, double TtfbMs)>> executeOne,
        long isolatedPeakRssKiB = 0,
        bool reportsTransportMetrics = true)
    {
        // Warmup to stabilize TieredPGO, socket pools, and Kestrel buffers at target concurrency.
        int lastResponseBytes = 0;
        if (concurrency <= 1)
        {
            for (int i = 0; i < warmupCount; i++)
            {
                (lastResponseBytes, _) = await executeOne().ConfigureAwait(false);
            }
        }
        else
        {
            int warmIdx = -1;
            Task[] warmWorkers = new Task[concurrency];
            for (int w = 0; w < concurrency; w++)
            {
                warmWorkers[w] = Task.Run(async () =>
                {
                    while (Interlocked.Increment(ref warmIdx) < warmupCount)
                    {
                        (int respBytes, _) = await executeOne().ConfigureAwait(false);
                        Volatile.Write(ref lastResponseBytes, respBytes);
                    }
                });
            }
            await Task.WhenAll(warmWorkers).ConfigureAwait(false);
        }

        // Force clean GC baseline before measuring allocations and collection counts.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        double[] latenciesMs = new double[measureCount];
        double[] ttfbsMs = new double[measureCount];
        long totalResponseBytes = 0;
        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        long wallStart = Stopwatch.GetTimestamp();

        if (concurrency <= 1)
        {
            for (int i = 0; i < measureCount; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                (int respBytes, double ttfb) = await executeOne().ConfigureAwait(false);
                long t1 = Stopwatch.GetTimestamp();
                latenciesMs[i] = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
                ttfbsMs[i] = ttfb;
                lastResponseBytes = respBytes;
                totalResponseBytes += respBytes;
            }
        }
        else
        {
            int nextIndex = -1;
            Task[] workers = new Task[concurrency];
            for (int w = 0; w < concurrency; w++)
            {
                workers[w] = Task.Run(async () =>
                {
                    while (true)
                    {
                        int idx = Interlocked.Increment(ref nextIndex);
                        if (idx >= measureCount) break;
                        long t0 = Stopwatch.GetTimestamp();
                        (int respBytes, double ttfb) = await executeOne().ConfigureAwait(false);
                        long t1 = Stopwatch.GetTimestamp();
                        latenciesMs[idx] = Stopwatch.GetElapsedTime(t0, t1).TotalMilliseconds;
                        ttfbsMs[idx] = ttfb;
                        Volatile.Write(ref lastResponseBytes, respBytes);
                        Interlocked.Add(ref totalResponseBytes, respBytes);
                    }
                });
            }
            await Task.WhenAll(workers).ConfigureAwait(false);
        }

        double elapsedSec = Stopwatch.GetElapsedTime(wallStart).TotalSeconds;
        long allocAfter = GC.GetTotalAllocatedBytes(precise: true);
        int gen0 = GC.CollectionCount(0) - gen0Before;
        int gen1 = GC.CollectionCount(1) - gen1Before;
        int gen2 = GC.CollectionCount(2) - gen2Before;

        Array.Sort(latenciesMs);
        Array.Sort(ttfbsMs);

        double sumMs = 0;
        for (int i = 0; i < latenciesMs.Length; i++) sumMs += latenciesMs[i];
        double meanMs = sumMs / latenciesMs.Length;
        double p50Ms = Percentile(latenciesMs, 0.50);
        double p95Ms = Percentile(latenciesMs, 0.95);
        double p99Ms = Percentile(latenciesMs, 0.99);
        double ttfbP50Ms = Percentile(ttfbsMs, 0.50);
        double reqPerSec = measureCount / elapsedSec;
        long totalPayloadBytes = ((long)measureCount * requestBytes) + totalResponseBytes;
        double mibPerSec = totalPayloadBytes / (1024.0 * 1024.0) / elapsedSec;
        double allocPerReq = (double)(allocAfter - allocBefore) / measureCount;
        double scale1k = 1000.0 / measureCount;

        return new E2eBenchmarkRow(
            suite,
            workload,
            operation,
            mode,
            concurrency,
            requestBytes,
            reportsTransportMetrics ? lastResponseBytes : null,
            measureCount,
            elapsedSec,
            reqPerSec,
            reportsTransportMetrics ? mibPerSec : null,
            meanMs,
            p50Ms,
            p95Ms,
            p99Ms,
            reportsTransportMetrics ? ttfbP50Ms : null,
            allocPerReq,
            gen0 * scale1k,
            gen1 * scale1k,
            gen2 * scale1k,
            isolatedPeakRssKiB);
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        if (sorted.Length == 1) return sorted[0];
        double idx = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi) return sorted[lo];
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
    }

    internal static long ReadCurrentProcessPeakRssKiB()
    {
        if (OperatingSystem.IsLinux() && File.Exists("/proc/self/status"))
        {
            foreach (string line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("VmHWM:", StringComparison.Ordinal))
                {
                    ReadOnlySpan<char> rest = line.AsSpan(6).Trim();
                    int space = rest.IndexOf(' ');
                    ReadOnlySpan<char> num = space > 0 ? rest[..space] : rest;
                    if (long.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out long kib))
                    {
                        return kib;
                    }
                }
            }
        }
        return Process.GetCurrentProcess().PeakWorkingSet64 / 1024;
    }

    internal static async Task<long> MeasureIsolatedPeakRssKiBAsync(string suite, string mode, string payloadTag, string operation)
    {
        string? exePath = Environment.ProcessPath;
        string entryAsm = typeof(Program).Assembly.Location;
        if (string.IsNullOrEmpty(exePath))
        {
            return 0;
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        // When launched via `dotnet <dll>`, pass the dll path first.
        if (Path.GetFileNameWithoutExtension(exePath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add(entryAsm);
        }
        psi.ArgumentList.Add("--rss-child");
        psi.ArgumentList.Add(suite);
        psi.ArgumentList.Add(mode);
        psi.ArgumentList.Add(payloadTag);
        psi.ArgumentList.Add(operation);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start RSS child process.");
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        await Task.WhenAll(stdoutTask, stderrTask, proc.WaitForExitAsync()).ConfigureAwait(false);
        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"RSS child ({suite}/{mode}/{payloadTag}/{operation}) failed with exit code {proc.ExitCode}: {stderr}");
        }

        foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("PEAK_RSS_KIB=", StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(13), NumberStyles.Integer, CultureInfo.InvariantCulture, out long kib))
            {
                return kib;
            }
        }
        throw new InvalidOperationException($"RSS child ({suite}/{mode}/{payloadTag}/{operation}) did not report PEAK_RSS_KIB. Output: {stdout}");
    }

    internal static void WriteCsv(string path, IReadOnlyList<E2eBenchmarkRow> rows, string commitSha)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var sb = new StringBuilder();
        sb.AppendLine("commit,os,runtime,suite,workload,operation,mode,concurrency,request_bytes,response_bytes,requests,elapsed_s,requests_per_second,mib_per_second,mean_ms,p50_ms,p95_ms,p99_ms,ttfb_p50_ms,managed_b_per_req,gen0_per_1k,gen1_per_1k,gen2_per_1k,peak_rss_kib,rps_ratio_vs_native,alloc_ratio_vs_native");

        string os = RuntimeInformation.OSDescription.Replace(',', ';');
        string runtime = RuntimeInformation.FrameworkDescription.Replace(',', ';');

        var nativeByKey = new Dictionary<(string, string, string, int), E2eBenchmarkRow>();
        foreach (E2eBenchmarkRow r in rows)
        {
            if (string.Equals(r.Mode, "native", StringComparison.Ordinal))
            {
                nativeByKey[(r.Suite, r.Workload, r.Operation, r.Concurrency)] = r;
            }
        }

        foreach (E2eBenchmarkRow r in rows)
        {
            double rpsRatio = 1.0;
            double allocRatio = 1.0;
            if (nativeByKey.TryGetValue((r.Suite, r.Workload, r.Operation, r.Concurrency), out E2eBenchmarkRow? native))
            {
                rpsRatio = native.RequestsPerSecond > 0 ? r.RequestsPerSecond / native.RequestsPerSecond : 0;
                allocRatio = native.AllocatedBytesPerReq > 0 ? r.AllocatedBytesPerReq / native.AllocatedBytesPerReq : 0;
            }

            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{commitSha},{os},{runtime},{r.Suite},{r.Workload},{r.Operation},{r.Mode},{r.Concurrency},{r.PayloadBytes},{r.ResponseBytes},{r.Requests},{r.ElapsedSeconds:F3},{r.RequestsPerSecond:F1},{r.MiBPerSecond:F2},{r.MeanMs:F4},{r.P50Ms:F4},{r.P95Ms:F4},{r.P99Ms:F4},{r.TtfbP50Ms:F4},{r.AllocatedBytesPerReq:F0},{r.Gen0Per1k:F2},{r.Gen1Per1k:F2},{r.Gen2Per1k:F2},{r.PeakRssKiB},{rpsRatio:F3},{allocRatio:F3}"));
        }

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    internal static void PrintSummaryTable(IReadOnlyList<E2eBenchmarkRow> rows)
    {
        var nativeByKey = new Dictionary<(string, string, string, int), E2eBenchmarkRow>();
        foreach (E2eBenchmarkRow r in rows)
        {
            if (string.Equals(r.Mode, "native", StringComparison.Ordinal))
            {
                nativeByKey[(r.Suite, r.Workload, r.Operation, r.Concurrency)] = r;
            }
        }

        Console.WriteLine();
        Console.WriteLine("| Suite | Workload | Op | Mode | c | req/s | vs Native | MiB/s | p50 ms | p95 ms | p99 ms | B/req | Alloc vs Native | Gen0/1k | Gen2/1k | Peak RSS KiB |");
        Console.WriteLine("| --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
        foreach (E2eBenchmarkRow r in rows)
        {
            string rpsVs = "1.00x";
            string allocVs = "1.00x";
            if (nativeByKey.TryGetValue((r.Suite, r.Workload, r.Operation, r.Concurrency), out E2eBenchmarkRow? native))
            {
                rpsVs = native.RequestsPerSecond > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{(r.RequestsPerSecond / native.RequestsPerSecond):F2}x")
                    : "-";
                allocVs = native.AllocatedBytesPerReq > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"{(r.AllocatedBytesPerReq / native.AllocatedBytesPerReq):F2}x")
                    : "-";
            }
            string throughput = r.MiBPerSecond?.ToString("F1", CultureInfo.InvariantCulture) ?? "-";
            string rss = r.PeakRssKiB > 0 ? r.PeakRssKiB.ToString("N0", CultureInfo.InvariantCulture) : "-";
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {r.Suite} | {r.Workload} | {r.Operation} | {r.Mode} | {r.Concurrency} | {r.RequestsPerSecond:N1} | {rpsVs} | {throughput} | {r.P50Ms:F3} | {r.P95Ms:F3} | {r.P99Ms:F3} | {r.AllocatedBytesPerReq:N0} | {allocVs} | {r.Gen0Per1k:F1} | {r.Gen2Per1k:F2} | {rss} |"));
        }
    }
}
