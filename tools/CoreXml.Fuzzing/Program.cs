using System.Globalization;
using SharpFuzz;

namespace CoreXml.Fuzzing;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "--generate-seeds":
                    string outDir = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "corpora");
                    SeedCorpusGenerator.GenerateAll(outDir);
                    Console.WriteLine($"Generated seed corpora under: {outDir}");
                    return 0;

                case "--replay":
                    if (args.Length < 3)
                    {
                        Console.Error.WriteLine("Usage: --replay <target> <file-or-dir>");
                        return 2;
                    }
                    return RunReplay(args[1], args[2]);

                case "--inproc":
                    if (args.Length < 4)
                    {
                        Console.Error.WriteLine("Usage: --inproc <target> <corpus-dir> <seconds> [crashes-dir] [seed]");
                        return 2;
                    }
                    string target = args[1];
                    string corpusDir = args[2];
                    double seconds = double.Parse(args[3], CultureInfo.InvariantCulture);
                    string crashesDir = args.Length > 4 ? args[4] : Path.Combine(Environment.CurrentDirectory, "crashes");
                    int seed = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 20261217;
                    InProcessFuzzer.FuzzSummary summary = InProcessFuzzer.Run(target, corpusDir, TimeSpan.FromSeconds(seconds), crashesDir, seed);
                    Console.WriteLine($"[SUMMARY] target={summary.Target} execs={summary.Executions} elapsed={summary.Elapsed.TotalSeconds:F2}s findings={summary.UniqueFindings}");
                    return summary.UniqueFindings == 0 ? 0 : 1;

                case "--help":
                case "-h":
                    PrintUsage();
                    return 0;
            }
        }

        string fuzzTarget = ResolveTarget(args);
        Fuzzer.LibFuzzer.Run(span => FuzzTargetRunner.Run(fuzzTarget, span));
        return 0;
    }

    private static string ResolveTarget(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--target", StringComparison.Ordinal) && i + 1 < args.Length)
                return args[i + 1];
            if (args[i].StartsWith("--target=", StringComparison.Ordinal))
                return args[i]["--target=".Length..];
        }

        return Environment.GetEnvironmentVariable("FUZZ_TARGET") is { Length: > 0 } envTarget
            ? envTarget
            : "reader";
    }

    private static int RunReplay(string target, string path)
    {
        string[] files = Directory.Exists(path)
            ? Directory.EnumerateFiles(path).Where(static f => !f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)).OrderBy(static f => f, StringComparer.Ordinal).ToArray()
            : [path];

        int failures = 0;
        foreach (string file in files)
        {
            byte[] data = File.ReadAllBytes(file);
            try
            {
                FuzzTargetRunner.Run(target, data);
                Console.WriteLine($"[OK] {file} ({data.Length} B)");
            }
            catch (Exception ex)
            {
                failures++;
                string hdr = data.Length >= 4
                    ? $"flags=0x{data[0]:X2} chunkHint={data[1]} mutation={data[2]} secondary={data[3]}"
                    : "<short>";
                Console.Error.WriteLine($"[FAIL] {file} ({data.Length} B, {hdr}): {ex}");
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            CoreXml Multi-Target Fuzzing Harness
            Targets: reader | pipe | c14n | xsw | zstd | soap | json | serializer | schema | container | encoding

            Modes:
              (default)                                     SharpFuzz Fuzzer.LibFuzzer.Run (uses FUZZ_TARGET or --target)
              --generate-seeds <output-dir>                 Generate all 8 seed corpora under <output-dir>
              --replay <target> <file-or-dir>               Deterministically replay one artifact or directory
              --inproc <target> <corpus> <secs> [out] [rng] Run bounded in-process mutation fuzzer
            """);
    }
}
