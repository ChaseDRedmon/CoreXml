using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace PubMedBench;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "--help" or "-h")
        {
            PrintUsage();
            return 0;
        }

        CliOptions options;
        try
        {
            options = ParseArgs(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"Argument error: {ex.Message}");
            PrintUsage();
            return 2;
        }

        if (options.GenerateAttrHeavyPath is string generatePath)
        {
            long writtenBytes = AttrHeavyGenerator.Generate(generatePath, options.TargetMb);
            Console.WriteLine(JsonReportWriter.FormatGenerateLine(generatePath, writtenBytes, options.TargetMb));
            return 0;
        }

        if (!File.Exists(options.FilePath))
        {
            Console.Error.WriteLine($"Input file not found: {options.FilePath}");
            return 2;
        }

        // Strict RAM isolation: load entire input XML into contiguous RAM BEFORE warmups or timing.
        byte[] buffer = File.ReadAllBytes(options.FilePath);
        long fileBytes = buffer.LongLength;

        int warmup = options.Verify ? 0 : options.Warmup;
        int iters = options.Verify ? 1 : options.Iters;
        string engineName = options.Engine == EngineKind.Stx ? "stx" : "sysxml";

        if (options.Tier == 1)
        {
            if (options.Workload != WorkloadKind.Scan && options.Workload != WorkloadKind.All)
            {
                Console.Error.WriteLine("Tier 1 supports only --workload scan.");
                return 2;
            }

            if (options.Engine == EngineKind.Stx)
            {
                bool doctypeSkipped = false;
                (ScanResult result, TimingStats stats) = Measure(
                    warmup,
                    iters,
                    multiThreaded: false,
                    fileBytes,
                    () => StxBenchmarks.Scan(buffer, out doctypeSkipped));

                long? decodedBytes = options.Verify
                    ? StxBenchmarks.ComputeDecodedTextBytes(buffer)
                    : null;

                long peakRssKb = BenchmarkMetrics.ReadPeakRssKb();
                Console.WriteLine(JsonReportWriter.FormatScanLine(
                    engineName,
                    options.RuntimeLabel,
                    tier: 1,
                    workload: "scan",
                    threads: 1,
                    fileBytes,
                    warmup,
                    iters,
                    stats,
                    peakRssKb,
                    doctypeSkipped,
                    textBytesMode: "raw",
                    result,
                    decodedBytes));
            }
            else
            {
                (ScanResult result, TimingStats stats) = Measure(
                    warmup,
                    iters,
                    multiThreaded: false,
                    fileBytes,
                    () => SysXmlBenchmarks.Scan(buffer));

                long peakRssKb = BenchmarkMetrics.ReadPeakRssKb();
                Console.WriteLine(JsonReportWriter.FormatScanLine(
                    engineName,
                    options.RuntimeLabel,
                    tier: 1,
                    workload: "scan",
                    threads: 1,
                    fileBytes,
                    warmup,
                    iters,
                    stats,
                    peakRssKb,
                    doctypePrologSkipped: false,
                    textBytesMode: "decoded",
                    result,
                    decodedTextBytes: null));
            }

            return 0;
        }

        if (options.Tier == 2)
        {
            bool runQ1 = options.Workload is WorkloadKind.Q1 or WorkloadKind.All;
            bool runQ2 = options.Workload is WorkloadKind.Q2 or WorkloadKind.All;
            bool runQ3 = options.Workload is WorkloadKind.Q3 or WorkloadKind.All;

            if (!runQ1 && !runQ2 && !runQ3)
            {
                Console.Error.WriteLine("Tier 2 supports --workload q1|q2|q3|all.");
                return 2;
            }

            if (runQ1)
            {
                bool doctypeSkipped = false;
                (Q1Result result, TimingStats stats) = options.Engine == EngineKind.Stx
                    ? Measure(warmup, iters, multiThreaded: false, fileBytes, () => StxBenchmarks.RunQ1(buffer, out doctypeSkipped))
                    : Measure(warmup, iters, multiThreaded: false, fileBytes, () => SysXmlBenchmarks.RunQ1(buffer));

                long peakRssKb = BenchmarkMetrics.ReadPeakRssKb();
                Console.WriteLine(JsonReportWriter.FormatQ1Line(
                    engineName,
                    options.RuntimeLabel,
                    tier: 2,
                    threads: 1,
                    fileBytes,
                    warmup,
                    iters,
                    stats,
                    peakRssKb,
                    doctypeSkipped,
                    result));
            }

            if (runQ2)
            {
                bool doctypeSkipped = false;
                (Q2Result result, TimingStats stats) = options.Engine == EngineKind.Stx
                    ? Measure(warmup, iters, multiThreaded: false, fileBytes, () => StxBenchmarks.RunQ2(buffer, out doctypeSkipped))
                    : Measure(warmup, iters, multiThreaded: false, fileBytes, () => SysXmlBenchmarks.RunQ2(buffer));

                long peakRssKb = BenchmarkMetrics.ReadPeakRssKb();
                Console.WriteLine(JsonReportWriter.FormatQ2Line(
                    engineName,
                    options.RuntimeLabel,
                    tier: 2,
                    threads: 1,
                    fileBytes,
                    warmup,
                    iters,
                    stats,
                    peakRssKb,
                    doctypeSkipped,
                    result));
            }

            if (runQ3)
            {
                bool doctypeSkipped = false;
                (Q3Result result, TimingStats stats) = options.Engine == EngineKind.Stx
                    ? Measure(warmup, iters, multiThreaded: false, fileBytes, () => StxBenchmarks.RunQ3(buffer, out doctypeSkipped))
                    : Measure(warmup, iters, multiThreaded: false, fileBytes, () => SysXmlBenchmarks.RunQ3(buffer));

                long peakRssKb = BenchmarkMetrics.ReadPeakRssKb();
                Console.WriteLine(JsonReportWriter.FormatQ3Line(
                    engineName,
                    options.RuntimeLabel,
                    tier: 2,
                    threads: 1,
                    fileBytes,
                    warmup,
                    iters,
                    stats,
                    peakRssKb,
                    doctypeSkipped,
                    result));
            }

            return 0;
        }

        if (options.Tier == 3)
        {
            if (options.Engine != EngineKind.Stx)
            {
                Console.Error.WriteLine("Tier 3 parallel chunked scan is only supported for --engine stx.");
                return 2;
            }

            if (options.Workload != WorkloadKind.Scan && options.Workload != WorkloadKind.All)
            {
                Console.Error.WriteLine("Tier 3 supports only --workload scan.");
                return 2;
            }

            var runner = new StxBenchmarks.ParallelScanRunner(options.Threads);
            bool doctypeSkipped = false;
            (ScanResult result, TimingStats stats) = Measure(
                warmup,
                iters,
                multiThreaded: options.Threads > 1,
                fileBytes,
                () => runner.Run(buffer, out doctypeSkipped));

            long? decodedBytes = options.Verify
                ? StxBenchmarks.ComputeDecodedTextBytes(buffer)
                : null;

            long peakRssKb = BenchmarkMetrics.ReadPeakRssKb();
            Console.WriteLine(JsonReportWriter.FormatScanLine(
                engineName,
                options.RuntimeLabel,
                tier: 3,
                workload: "scan",
                threads: options.Threads,
                fileBytes,
                warmup,
                iters,
                stats,
                peakRssKb,
                doctypeSkipped,
                textBytesMode: "raw",
                result,
                decodedBytes));

            return 0;
        }

        Console.Error.WriteLine($"Unsupported tier: {options.Tier}");
        return 2;
    }

    private static (TResult Result, TimingStats Stats) Measure<TResult>(
        int warmup,
        int iters,
        bool multiThreaded,
        long fileBytes,
        Func<TResult> work)
        where TResult : struct, IEquatable<TResult>
    {
        TResult baseline = default;
        bool hasBaseline = false;

        for (int i = 0; i < warmup; i++)
        {
            long warmupStart = Stopwatch.GetTimestamp();
            baseline = work();
            hasBaseline = true;

            // .NET TieredCompilation waits ~100 ms (TC_CallCountingDelayMs) before promoting hot methods
            // from R2R -> Tier-0 PGO -> Tier-1 PGO. On fast runs (e.g. 10 MB files or 12-thread Tier 3),
            // allow background tier-up between warmups so timed iterations measure steady-state Tier-1 code
            // instead of Tier-0 PGO counter contention. Zero sleep on NativeAOT or slow warmups >= 150 ms.
            if (RuntimeFeature.IsDynamicCodeCompiled)
            {
                double elapsedMs = Stopwatch.GetElapsedTime(warmupStart).TotalMilliseconds;
                int settleMs = (int)Math.Ceiling(150.0 - elapsedMs);
                if (settleMs > 0)
                {
                    Thread.Sleep(settleMs);
                }
            }
        }

        double[] msSamples = new double[iters];
        long[] allocSamples = new long[iters];

        for (int i = 0; i < iters; i++)
        {
            long allocBefore = multiThreaded
                ? GC.GetTotalAllocatedBytes(precise: true)
                : GC.GetAllocatedBytesForCurrentThread();

            long startTimestamp = Stopwatch.GetTimestamp();
            TResult result = work();
            TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);

            long allocAfter = multiThreaded
                ? GC.GetTotalAllocatedBytes(precise: true)
                : GC.GetAllocatedBytesForCurrentThread();

            if (!hasBaseline)
            {
                baseline = result;
                hasBaseline = true;
            }
            else if (!baseline.Equals(result))
            {
                throw new InvalidOperationException(
                    $"Non-deterministic benchmark result detected across iterations: expected {baseline}, got {result}.");
            }

            msSamples[i] = elapsed.TotalMilliseconds;
            allocSamples[i] = Math.Max(0L, allocAfter - allocBefore);
        }

        TimingStats stats = BenchmarkMetrics.ComputeStats(msSamples, allocSamples, fileBytes);
        return (baseline, stats);
    }

    private static CliOptions ParseArgs(string[] args)
    {
        EngineKind? engine = null;
        string? filePath = null;
        int? tier = null;
        WorkloadKind? workload = null;
        int warmup = 3;
        int iters = 20;
        int threads = 1;
        bool verify = false;
        string? runtimeLabel = null;
        string? generatePath = null;
        int targetMb = 10;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--engine":
                {
                    string val = RequireValue(args, ref i, arg);
                    engine = val switch
                    {
                        "stx" => EngineKind.Stx,
                        "sysxml" => EngineKind.SysXml,
                        _ => throw new ArgumentException($"Unknown engine '{val}'. Expected 'stx' or 'sysxml'."),
                    };
                    break;
                }
                case "--file":
                    filePath = RequireValue(args, ref i, arg);
                    break;
                case "--tier":
                {
                    string val = RequireValue(args, ref i, arg);
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int t) || t is < 1 or > 3)
                    {
                        throw new ArgumentException($"Invalid --tier '{val}'. Expected 1, 2, or 3.");
                    }

                    tier = t;
                    break;
                }
                case "--workload":
                {
                    string val = RequireValue(args, ref i, arg);
                    workload = val switch
                    {
                        "scan" => WorkloadKind.Scan,
                        "q1" => WorkloadKind.Q1,
                        "q2" => WorkloadKind.Q2,
                        "q3" => WorkloadKind.Q3,
                        "all" => WorkloadKind.All,
                        _ => throw new ArgumentException($"Unknown --workload '{val}'. Expected scan|q1|q2|q3|all."),
                    };
                    break;
                }
                case "--warmup":
                {
                    string val = RequireValue(args, ref i, arg);
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) || w < 0)
                    {
                        throw new ArgumentException($"Invalid --warmup '{val}'. Expected integer >= 0.");
                    }

                    warmup = w;
                    break;
                }
                case "--iters":
                {
                    string val = RequireValue(args, ref i, arg);
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int it) || it < 1)
                    {
                        throw new ArgumentException($"Invalid --iters '{val}'. Expected integer >= 1.");
                    }

                    iters = it;
                    break;
                }
                case "--threads":
                {
                    string val = RequireValue(args, ref i, arg);
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int th) || th < 1)
                    {
                        throw new ArgumentException($"Invalid --threads '{val}'. Expected integer >= 1.");
                    }

                    threads = th;
                    break;
                }
                case "--verify":
                    verify = true;
                    break;
                case "--runtime-label":
                    runtimeLabel = RequireValue(args, ref i, arg);
                    break;
                case "--generate-attr-heavy":
                    generatePath = RequireValue(args, ref i, arg);
                    break;
                case "--target-mb":
                {
                    string val = RequireValue(args, ref i, arg);
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mb) || mb < 1)
                    {
                        throw new ArgumentException($"Invalid --target-mb '{val}'. Expected integer >= 1.");
                    }

                    targetMb = mb;
                    break;
                }
                case "--help":
                case "-h":
                    throw new ArgumentException("Help requested.");
                default:
                    throw new ArgumentException($"Unknown argument '{arg}'.");
            }
        }

        if (generatePath is not null)
        {
            return new CliOptions(
                EngineKind.Stx,
                string.Empty,
                Tier: 1,
                WorkloadKind.Scan,
                warmup,
                iters,
                threads,
                verify,
                runtimeLabel ?? BenchmarkMetrics.DetectRuntimeLabel(),
                generatePath,
                targetMb);
        }

        if (engine is null)
        {
            throw new ArgumentException("Missing required argument --engine <stx|sysxml>.");
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Missing required argument --file <path>.");
        }

        if (tier is null)
        {
            throw new ArgumentException("Missing required argument --tier <1|2|3>.");
        }

        WorkloadKind effectiveWorkload = workload ?? (tier.Value == 2 ? WorkloadKind.All : WorkloadKind.Scan);

        return new CliOptions(
            engine.Value,
            filePath,
            tier.Value,
            effectiveWorkload,
            warmup,
            iters,
            threads,
            verify,
            runtimeLabel ?? BenchmarkMetrics.DetectRuntimeLabel(),
            GenerateAttrHeavyPath: null,
            targetMb);
    }

    private static string RequireValue(string[] args, ref int index, string flag)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Flag '{flag}' requires a value.");
        }

        index++;
        return args[index];
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine("Usage:");
        Console.Error.WriteLine("  PubMedBench --engine <stx|sysxml> --file <path> --tier <1|2|3> [--workload <scan|q1|q2|q3|all>] [--warmup <3>] [--iters <20>] [--threads <1>] [--verify] [--runtime-label <label>]");
        Console.Error.WriteLine("  PubMedBench --generate-attr-heavy <outpath> [--target-mb <10>]");
    }
}
