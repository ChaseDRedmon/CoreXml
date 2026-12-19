using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography.Xml;
using System.Text;
using Microsoft.IdentityModel.Tokens.Saml2;
using SystemTextXml.Cryptography.Benchmarks;

string? fixturesDir = null;
string? stageCsv = null;
string? e2eCsv = null;
bool runStages = true;
bool runE2E = true;
bool runSoap11 = false;
bool verifyOnly = false;
string? soap11Csv = null;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--fixtures" when i + 1 < args.Length:
            fixturesDir = args[++i];
            break;
        case "--stage-csv" when i + 1 < args.Length:
            stageCsv = args[++i];
            break;
        case "--e2e-csv" when i + 1 < args.Length:
            e2eCsv = args[++i];
            break;
        case "--soap11-csv" when i + 1 < args.Length:
            soap11Csv = args[++i];
            break;
        case "--stages-only":
            runE2E = false;
            runSoap11 = false;
            break;
        case "--e2e-only":
            runStages = false;
            runSoap11 = false;
            break;
        case "--soap11-only":
            runStages = false;
            runE2E = false;
            runSoap11 = true;
            break;
        case "--verify":
            verifyOnly = true;
            break;
    }
}

fixturesDir ??= Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../tools/XuaVerification/fixtures"));

Console.WriteLine($"Runtime={Environment.Version} OS={RuntimeInformation.OSDescription} Arch={RuntimeInformation.ProcessArchitecture} CPUs={Environment.ProcessorCount}");
Console.WriteLine($"SignedXml={typeof(SignedXml).Assembly.GetName().Version} IdentityModel={typeof(Saml2SecurityTokenHandler).Assembly.GetName().Version}");

if (verifyOnly && !runSoap11)
{
    StageBenchmarks.VerifyModernAlgorithms();
    Console.WriteLine("PASS modern-algorithm-verify");
    return;
}

if ((runStages || runE2E) && !Directory.Exists(fixturesDir))
    throw new DirectoryNotFoundException($"XUA fixture directory not found: {fixturesDir}");

if (runStages)
{
    List<StageMetric> stageResults = await StageBenchmarks.RunAllAsync(fixturesDir);
    Console.WriteLine();
    Console.WriteLine("=== STAGE BASELINE RESULTS ===");
    Console.WriteLine("suite | workload | stage | enc | wire_B | mean_us | MiB/s | p50_us | p95_us | alloc_B/op | gen0/1k | peak_MiB | rss_MiB");
    foreach (StageMetric m in stageResults)
    {
        double mibPerSec = m.MeanUs > 0 ? (m.WireBytes / (1024.0 * 1024.0)) / (m.MeanUs / 1_000_000.0) : 0.0;
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1} | {2} | {3} | {4} | {5:F1} | {6:F1} | {7:F1} | {8:F1} | {9} | {10:F1} | {11:F1} | {12:F1}",
            m.Suite, m.Workload, m.Stage, m.EncodingName, m.WireBytes, m.MeanUs, mibPerSec, m.P50Us, m.P95Us, m.AllocBytesPerOp, m.Gen0Per1k, m.PeakManagedMiB, m.PeakRssMiB));
    }

    if (stageCsv is not null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(stageCsv))!);
        var sb = new StringBuilder();
        sb.AppendLine("runtime,suite,workload,stage,encoding,wire_bytes,iterations,mean_us,p50_us,p95_us,p99_us,alloc_bytes_per_op,gen0_per_1k,gen1_per_1k,gen2_per_1k,peak_managed_mib,peak_rss_mib,input_sha256");
        foreach (StageMetric m in stageResults)
        {
            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},{7:F2},{8:F2},{9:F2},{10:F2},{11},{12:F2},{13:F2},{14:F2},{15:F2},{16:F2},{17}",
                Environment.Version, m.Suite, m.Workload, m.Stage, m.EncodingName, m.WireBytes, m.Iterations,
                m.MeanUs, m.P50Us, m.P95Us, m.P99Us, m.AllocBytesPerOp, m.Gen0Per1k, m.Gen1Per1k, m.Gen2Per1k,
                m.PeakManagedMiB, m.PeakRssMiB, m.InputSha256));
        }
        File.WriteAllText(stageCsv, sb.ToString());
    }
}

if (runE2E)
{
    List<SoapE2EMetric> e2eResults = await SoapE2EBenchmarks.RunAllAsync(fixturesDir);
    Console.WriteLine();
    Console.WriteLine("=== COREWCF SIGNED XUA E2E RESULTS ===");
    Console.WriteLine("route | scenario | C | wire_B | req/s | p50_ms | p95_ms | p99_ms | verify_p50_ms | alloc_B/req | peak_MiB | rss_MiB");
    foreach (SoapE2EMetric m in e2eResults)
    {
        Console.WriteLine(string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1} | {2} | {3} | {4:F1} | {5:F3} | {6:F3} | {7:F3} | {8:F3} | {9} | {10:F1} | {11:F1}",
            m.Route, m.Scenario, m.Concurrency, m.WireBytes, m.ReqPerSec, m.TotalP50Ms, m.TotalP95Ms, m.TotalP99Ms, m.VerifyP50Ms, m.AllocBytesPerReq, m.PeakManagedMiB, m.PeakRssMiB));
    }

    if (e2eCsv is not null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(e2eCsv))!);
        var sb = new StringBuilder();
        sb.AppendLine("runtime,route,scenario,concurrency,wire_bytes,requests,req_per_sec,total_p50_ms,total_p95_ms,total_p99_ms,verify_p50_ms,alloc_bytes_per_req,peak_managed_mib,peak_rss_mib");
        foreach (SoapE2EMetric m in e2eResults)
        {
            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6:F2},{7:F4},{8:F4},{9:F4},{10:F4},{11},{12:F2},{13:F2}",
                Environment.Version, m.Route, m.Scenario, m.Concurrency, m.WireBytes, m.Requests, m.ReqPerSec,
                m.TotalP50Ms, m.TotalP95Ms, m.TotalP99Ms, m.VerifyP50Ms, m.AllocBytesPerReq, m.PeakManagedMiB, m.PeakRssMiB));
        }
        File.WriteAllText(e2eCsv, sb.ToString());
    }
}

if (runSoap11)
{
    List<Soap11BenchMetric> soap11Results = await Soap11E2EBenchmarks.RunAllAsync(verifyOnly);
    if (!verifyOnly)
    {
        Console.WriteLine();
        Console.WriteLine("=== COREWCF SOAP 1.1 VS SOAP 1.2 LOOPBACK RESULTS ===");
        Console.WriteLine("variant | mode | payload_KiB | wire_B | req/s | p50_ms | p95_ms | B/req | gen0/1/2 | rss_MiB");
        foreach (Soap11BenchMetric m in soap11Results)
        {
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0} | {1} | {2} | {3} | {4:F1} | {5:F3} | {6:F3} | {7} | {8}/{9}/{10} | {11:F1}",
                m.Variant, m.Mode, m.PayloadKiB, m.WireBytes, m.ReqPerSec, m.P50Ms, m.P95Ms, m.AllocBytesPerReq, m.Gen0, m.Gen1, m.Gen2, m.PeakRssMiB));
        }

        if (soap11Csv is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(soap11Csv))!);
            var sb = new StringBuilder();
            sb.AppendLine("runtime,variant,mode,payload_kib,wire_bytes,requests,req_per_sec,p50_ms,p95_ms,alloc_bytes_per_req,gen0,gen1,gen2,peak_rss_mib");
            foreach (Soap11BenchMetric m in soap11Results)
            {
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6:F2},{7:F4},{8:F4},{9},{10},{11},{12},{13:F2}",
                    Environment.Version, m.Variant, m.Mode, m.PayloadKiB, m.WireBytes, m.Requests, m.ReqPerSec,
                    m.P50Ms, m.P95Ms, m.AllocBytesPerReq, m.Gen0, m.Gen1, m.Gen2, m.PeakRssMiB));
            }
            File.WriteAllText(soap11Csv, sb.ToString());
        }
    }
}
