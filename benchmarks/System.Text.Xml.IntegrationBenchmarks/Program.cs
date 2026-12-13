using System.Diagnostics;

namespace System.Text.Xml.IntegrationBenchmarks;

internal static class Program
{
    internal static async Task<int> Main(string[] args)
    {
        if (ZstdDirectorySuite.Enabled && args is ["--zstd-child", ..])
            return await ZstdDirectorySuite.RunChildAsync(args).ConfigureAwait(false);

        if (args.Length >= 5 && string.Equals(args[0], "--rss-child", StringComparison.Ordinal))
        {
            string suite = args[1];
            string mode = args[2];
            string payloadTag = args[3];
            string operation = args[4];
            if (string.Equals(suite, "aspnetcore", StringComparison.Ordinal))
            {
                await AspNetCoreBenchmarks.RunIsolatedRssChildAsync(mode, payloadTag, operation).ConfigureAwait(false);
                return 0;
            }
            if (string.Equals(suite, "corewcf", StringComparison.Ordinal))
            {
                await CoreWcfBenchmarks.RunIsolatedRssChildAsync(mode, payloadTag).ConfigureAwait(false);
                return 0;
            }
            Console.Error.WriteLine($"Unknown RSS child suite '{suite}'.");
            return 2;
        }

        if (args.Length != 0 && args[0] == "--fhir-transcode")
            return await FhirTranscodeBenchmarks.RunAsync(args).ConfigureAwait(false);

        bool verifyOnly = false;
        bool runAll = false;
        string suiteFilter = "all";
        string? csvPath = null;
        string commitSha = "unknown";

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--e2e-verify", StringComparison.Ordinal))
            {
                verifyOnly = true;
            }
            else if (string.Equals(arg, "--run-all", StringComparison.Ordinal))
            {
                runAll = true;
            }
            else if (string.Equals(arg, "--suite", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) { Console.Error.WriteLine("Missing value for --suite."); return 2; }
                suiteFilter = args[++i];
                if (suiteFilter is not ("all" or "aspnetcore" or "corewcf" or "tefca" or "carequality" or "fhir" or "healthcare") &&
                    !(ZstdDirectorySuite.Enabled && suiteFilter == "zstd"))
                {
                    Console.Error.WriteLine($"Unknown benchmark suite '{suiteFilter}'.");
                    return 2;
                }
            }
            else if (string.Equals(arg, "--csv", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) { Console.Error.WriteLine("Missing value for --csv."); return 2; }
                csvPath = args[++i];
            }
            else if (string.Equals(arg, "--commit", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) { Console.Error.WriteLine("Missing value for --commit."); return 2; }
                commitSha = args[++i];
            }
            else
            {
                string additional = ZstdDirectorySuite.Enabled ? "|zstd" : "";
                Console.Error.WriteLine($"Unknown argument: '{arg}'. Usage: --e2e-verify | --run-all [--suite all|aspnetcore|corewcf|tefca|carequality|fhir|healthcare{additional}] [--csv <path>] [--commit <sha>]");
                return 2;
            }
        }

        var sw = Stopwatch.StartNew();
        if (suiteFilter == "zstd")
            return await ZstdDirectorySuite.RunAsync(verifyOnly || !runAll, csvPath, commitSha).ConfigureAwait(false);
        if (ZstdDirectorySuite.Enabled && suiteFilter == "all" && (verifyOnly || !runAll))
            await ZstdDirectorySuite.RunAsync(true, null, commitSha).ConfigureAwait(false);
        // Always run correctness preflight before timed measurement.
        if (suiteFilter is "all" or "aspnetcore")
        {
            await AspNetCoreBenchmarks.VerifyAllAsync().ConfigureAwait(false);
        }
        if (suiteFilter is "all" or "corewcf")
        {
            await CoreWcfBenchmarks.VerifyAllAsync().ConfigureAwait(false);
        }
        if (suiteFilter is "all" or "tefca" or "healthcare")
        {
            await TefcaBenchmarks.VerifyAllAsync().ConfigureAwait(false);
        }
        if (suiteFilter is "all" or "carequality" or "healthcare")
        {
            await CarequalityBenchmarks.VerifyAllAsync().ConfigureAwait(false);
        }
        if (suiteFilter is "all" or "fhir" or "healthcare")
        {
            await FhirDirectoryBenchmarks.VerifyAllAsync().ConfigureAwait(false);
        }

        if (verifyOnly || !runAll)
        {
            Console.WriteLine($"[e2e-verify] ALL PASSED in {sw.Elapsed.TotalSeconds:F2}s.");
            return 0;
        }

        var allRows = new List<E2eBenchmarkRow>();
        if (suiteFilter is "all" or "aspnetcore")
        {
            allRows.AddRange(await AspNetCoreBenchmarks.RunBenchmarksAsync().ConfigureAwait(false));
        }
        if (suiteFilter is "all" or "corewcf")
        {
            allRows.AddRange(await CoreWcfBenchmarks.RunBenchmarksAsync().ConfigureAwait(false));
        }
        if (suiteFilter is "all" or "tefca" or "healthcare")
        {
            allRows.AddRange(await TefcaBenchmarks.RunBenchmarksAsync().ConfigureAwait(false));
        }
        if (suiteFilter is "all" or "carequality" or "healthcare")
        {
            allRows.AddRange(await CarequalityBenchmarks.RunBenchmarksAsync().ConfigureAwait(false));
        }
        if (suiteFilter is "all" or "fhir" or "healthcare")
        {
            allRows.AddRange(await FhirDirectoryBenchmarks.RunBenchmarksAsync().ConfigureAwait(false));
        }

        BenchmarkMetrics.PrintSummaryTable(allRows);
        if (!string.IsNullOrEmpty(csvPath))
        {
            BenchmarkMetrics.WriteCsv(csvPath, allRows, commitSha);
            Console.WriteLine($"\nWrote {allRows.Count} rows to {csvPath}");
        }

        return 0;
    }
}
