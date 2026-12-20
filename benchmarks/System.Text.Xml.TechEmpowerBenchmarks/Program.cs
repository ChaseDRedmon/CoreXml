using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;

namespace SystemTextXml.TechEmpowerBenchmarks;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        bool verifyOnly = false;
        bool childServer = false;
        bool serveOnly = false;
        string suite = "all";
        string mvcMode = "none";
        string? serverCpus = null;
        string? urls = null;
        string? csvPath = null;
        int port = 0;
        int warmupMs = 1000;
        bool warmupExplicit = false;
        int? mvcWarmupMsArg = null;
        int durationMs = 2000;
        int[] sweepConnections = [64, 128, 256, 512];
        int[] ladderConnections = [128];

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--verify":
                    verifyOnly = true;
                    break;
                case "--child-server":
                    childServer = true;
                    break;
                case "--serve-only":
                    serveOnly = true;
                    break;
                case "--suite" when i + 1 < args.Length:
                    suite = args[++i];
                    break;
                case "--mvc-mode" when i + 1 < args.Length:
                    mvcMode = args[++i];
                    break;
                case "--server-cpus" when i + 1 < args.Length:
                    serverCpus = args[++i];
                    break;
                case "--urls" when i + 1 < args.Length:
                    urls = args[++i];
                    break;
                case "--csv" when i + 1 < args.Length:
                    csvPath = args[++i];
                    break;
                case "--port" when i + 1 < args.Length:
                    port = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--warmup-ms" when i + 1 < args.Length:
                    warmupMs = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    warmupExplicit = true;
                    break;
                case "--mvc-warmup-ms" when i + 1 < args.Length:
                    mvcWarmupMsArg = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--duration-ms" when i + 1 < args.Length:
                    durationMs = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--connections" when i + 1 < args.Length:
                    int[] both = ParseIntList(args[++i]);
                    sweepConnections = both;
                    ladderConnections = both;
                    break;
                case "--sweep-connections" when i + 1 < args.Length:
                    sweepConnections = ParseIntList(args[++i]);
                    break;
                case "--ladder-connections" when i + 1 < args.Length:
                    ladderConnections = ParseIntList(args[++i]);
                    break;
                default:
                    throw new ArgumentException($"Unknown or incomplete argument '{args[i]}'.");
            }
        }

        if (childServer)
        {
            await RunChildServerAsync(port, mvcMode).ConfigureAwait(false);
            return 0;
        }

        if (serveOnly)
        {
            await using WebApplication app = KestrelServer.Build(urls ?? "http://127.0.0.1:8080", 0, mvcMode);
            await app.StartAsync().ConfigureAwait(false);
            Console.WriteLine($"SERVING {urls ?? "http://127.0.0.1:8080"} (mvc-mode={mvcMode})");
            await app.WaitForShutdownAsync().ConfigureAwait(false);
            return 0;
        }

        Console.WriteLine($"TechEmpower Serialization Benchmark | .NET {Environment.Version} | CPUs={Environment.ProcessorCount} | ServerGC={System.Runtime.GCSettings.IsServerGC} | ServerCpus={serverCpus ?? "unpinned"}");

        if (verifyOnly)
        {
            InProcessSuite.VerifyAll();
            await VerifyHttpEndpointsAsync(serverCpus).ConfigureAwait(false);
            Console.WriteLine("PASS techempower-verify");
            return 0;
        }

        bool runsHttp = string.Equals(suite, "all", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(suite, "http", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(suite, "mvc", StringComparison.OrdinalIgnoreCase);
        bool childUsesServerGc = System.Runtime.GCSettings.IsServerGC ||
            Environment.GetEnvironmentVariable("DOTNET_gcServer") is null;
        if (runsHttp && Environment.Version.Major == 10 && childUsesServerGc &&
            !string.Equals(Environment.GetEnvironmentVariable("DOTNET_GCDynamicAdaptationMode"), "0", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("WARNING: .NET 10 Server GC with DATAS enabled (DOTNET_GCDynamicAdaptationMode!=0) can corrupt process-wide /__metrics allocation deltas due to dotnet/runtime#118826; set DOTNET_GCDynamicAdaptationMode=0 for HTTP/MVC suites.");
        }

        var inProcRows = new List<InProcRow>();
        var httpRows = new List<HttpBenchRow>();

        if (string.Equals(suite, "all", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(suite, "inproc", StringComparison.OrdinalIgnoreCase))
        {
            inProcRows.AddRange(InProcessSuite.RunAll(Math.Min(warmupMs, 300), Math.Min(durationMs, 800)));
            PrintInProcTable(inProcRows);
        }

        if (string.Equals(suite, "all", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(suite, "http", StringComparison.OrdinalIgnoreCase))
        {
            httpRows.AddRange(await RunHttpMiddlewareSuiteAsync(serverCpus, sweepConnections, ladderConnections, warmupMs, durationMs).ConfigureAwait(false));
        }

        if (string.Equals(suite, "all", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(suite, "mvc", StringComparison.OrdinalIgnoreCase))
        {
            int mvcWarmupMs = mvcWarmupMsArg ?? (warmupExplicit ? warmupMs : 6000);
            httpRows.AddRange(await RunMvcSuiteAsync(serverCpus, ladderConnections, mvcWarmupMs, durationMs).ConfigureAwait(false));
        }

        if (httpRows.Count > 0)
        {
            PrintHttpTable(httpRows);
        }

        if (csvPath is not null)
        {
            WriteCsv(csvPath, inProcRows, httpRows);
            Console.WriteLine($"Wrote CSV: {csvPath}");
        }

        return 0;
    }

    private static int[] ParseIntList(string raw) =>
        raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();

    private static async Task RunChildServerAsync(int port, string mvcMode)
    {
        await using WebApplication app = KestrelServer.Build(urls: null, port, mvcMode);
        await app.StartAsync().ConfigureAwait(false);
        int boundPort = KestrelServer.GetBoundPort(app);
        await Console.Out.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"READY {boundPort}")).ConfigureAwait(false);
        await Console.Out.FlushAsync().ConfigureAwait(false);
        // Stay alive until parent closes stdin.
        while (await Console.In.ReadLineAsync().ConfigureAwait(false) is not null)
        {
        }
        await app.StopAsync().ConfigureAwait(false);
    }

    private static async Task VerifyHttpEndpointsAsync(string? serverCpus)
    {
        Console.WriteLine("[verify] Split-process Kestrel middleware endpoints...");
        await WithChildServerAsync("none", serverCpus, async port =>
        {
            static void AssertJsonHello(ReadOnlyMemory<byte> b)
            {
                string s = Encoding.UTF8.GetString(b.Span);
                if (!string.Equals(s, """{"message":"Hello, World!"}""", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Expected JSON hello, got '{s}'");
            }
            static void AssertCompactXmlHello(ReadOnlyMemory<byte> b)
            {
                string s = Encoding.UTF8.GetString(b.Span);
                if (!string.Equals(s, "<message>Hello, World!</message>", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Expected 32 B XML hello, got '{s}'");
            }
            static void AssertWrappedXmlHello(ReadOnlyMemory<byte> b)
            {
                string s = Encoding.UTF8.GetString(b.Span);
                if (!string.Equals(s, "<Message><message>Hello, World!</message></Message>", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Expected 51 B XML hello, got '{s}'");
            }

            await HttpLoadGenerator.VerifyEndpointAsync(port, "/json", "application/json", AssertJsonHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/json-writer", "application/json", AssertJsonHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/json-reflection", "application/json", AssertJsonHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/json-async", "application/json", AssertJsonHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/xml-stx", "application/xml", AssertCompactXmlHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/xml-stx-writer", "application/xml", AssertCompactXmlHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/xml-stx-reflection", "application/xml", AssertCompactXmlHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/xml-stx-async", "application/xml", AssertCompactXmlHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/xml-stx-elem", "application/xml", AssertWrappedXmlHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/xml-bcl", "application/xml", AssertCompactXmlHello).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/xml-dcs", "application/xml", b =>
            {
                if (!Encoding.UTF8.GetString(b.Span).Contains("Hello, World!", StringComparison.Ordinal))
                    throw new InvalidOperationException("DCS hello invalid.");
            }).ConfigureAwait(false);

            await HttpLoadGenerator.VerifyEndpointAsync(port, "/queries/xml", "application/xml", b =>
            {
                if (TfbSerializers.ReadStxSourceGen<TfbWorldsResponse>(b.Span)?.Worlds.Count != 20) throw new InvalidOperationException("queries/xml");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/queries/json", "application/json", b =>
            {
                if (TfbSerializers.ReadStjSourceGen<TfbWorldsResponse>(b.Span)?.Worlds.Count != 20) throw new InvalidOperationException("queries/json");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/queries/bcl", "application/xml", b =>
            {
                if (TfbSerializers.ReadBclXml<TfbWorldsResponse>(b, TfbSerializers.BclWorlds)?.Worlds.Count != 20) throw new InvalidOperationException("queries/bcl");
            }).ConfigureAwait(false);

            await HttpLoadGenerator.VerifyEndpointAsync(port, "/fortunes/xml", "application/xml", b =>
            {
                if (TfbSerializers.ReadStxSourceGen<TfbFortunesResponse>(b.Span)?.Fortunes.Count != 13) throw new InvalidOperationException("fortunes/xml");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/fortunes/json", "application/json", b =>
            {
                if (TfbSerializers.ReadStjSourceGen<TfbFortunesResponse>(b.Span)?.Fortunes.Count != 13) throw new InvalidOperationException("fortunes/json");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/fortunes/bcl", "application/xml", b =>
            {
                if (TfbSerializers.ReadBclXml<TfbFortunesResponse>(b, TfbSerializers.BclFortunes)?.Fortunes.Count != 13) throw new InvalidOperationException("fortunes/bcl");
            }).ConfigureAwait(false);

            await HttpLoadGenerator.VerifyEndpointAsync(port, "/camt053/1/xml", "application/xml", b =>
            {
                if (TfbSerializers.ReadStxSourceGen<Camt053Message>(b.Span)?.Entries.Count != 1) throw new InvalidOperationException("camt053/1/xml");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/camt053/1/json", "application/json", b =>
            {
                if (TfbSerializers.ReadStjSourceGen<Camt053Message>(b.Span)?.Entries.Count != 1) throw new InvalidOperationException("camt053/1/json");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/camt053/1/bcl", "application/xml", b =>
            {
                if (TfbSerializers.ReadBclXml<Camt053Message>(b, TfbSerializers.BclCamt053)?.Entries.Count != 1) throw new InvalidOperationException("camt053/1/bcl");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/camt053/10/xml", "application/xml", b =>
            {
                if (TfbSerializers.ReadStxSourceGen<Camt053Message>(b.Span)?.Entries.Count != 10) throw new InvalidOperationException("camt053/10/xml");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/camt053/10/json", "application/json", b =>
            {
                if (TfbSerializers.ReadStjSourceGen<Camt053Message>(b.Span)?.Entries.Count != 10) throw new InvalidOperationException("camt053/10/json");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/camt053/10/bcl", "application/xml", b =>
            {
                if (TfbSerializers.ReadBclXml<Camt053Message>(b, TfbSerializers.BclCamt053)?.Entries.Count != 10) throw new InvalidOperationException("camt053/10/bcl");
            }).ConfigureAwait(false);

            await HttpLoadGenerator.VerifyEndpointAsync(port, "/pain001/10/xml", "application/xml", b =>
            {
                if (TfbSerializers.ReadStxSourceGen<Pain001Message>(b.Span)?.Transactions.Count != 10) throw new InvalidOperationException("pain001/10/xml");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/pain001/10/json", "application/json", b =>
            {
                if (TfbSerializers.ReadStjSourceGen<Pain001Message>(b.Span)?.Transactions.Count != 10) throw new InvalidOperationException("pain001/10/json");
            }).ConfigureAwait(false);
            await HttpLoadGenerator.VerifyEndpointAsync(port, "/pain001/10/bcl", "application/xml", b =>
            {
                if (TfbSerializers.ReadBclXml<Pain001Message>(b, TfbSerializers.BclPain001)?.Transactions.Count != 10) throw new InvalidOperationException("pain001/10/bcl");
            }).ConfigureAwait(false);

            Console.WriteLine("  [PASS] All 26 middleware endpoints (Status 200, Server, Date, Content-Type, body verified).");
        }).ConfigureAwait(false);

        foreach (string mode in new[] { "stj-sourcegen", "stx-sourcegen", "bcl-xml" })
        {
            string expectedCt = string.Equals(mode, "stj-sourcegen", StringComparison.Ordinal) ? "application/json" : "application/xml";
            await WithChildServerAsync(mode, serverCpus, async port =>
            {
                await HttpLoadGenerator.VerifyEndpointAsync(port, "/mvc/hello", expectedCt, b =>
                {
                    if (string.Equals(mode, "stj-sourcegen", StringComparison.Ordinal))
                    {
                        if (!string.Equals(JsonSerializer.Deserialize(b.Span, TfbJsonContext.Default.TfbCompactHelloMessage)?.Message, "Hello, World!", StringComparison.Ordinal))
                            throw new InvalidOperationException($"MVC {mode} hello failed.");
                    }
                    else if (!string.Equals(TfbSerializers.ReadStxSourceGen<TfbCompactHelloMessage>(b.Span)?.Message, "Hello, World!", StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException($"MVC {mode} hello failed.");
                    }
                }).ConfigureAwait(false);

                await HttpLoadGenerator.VerifyEndpointAsync(port, "/mvc/camt053-10", expectedCt, b =>
                {
                    int? count = string.Equals(mode, "stj-sourcegen", StringComparison.Ordinal)
                        ? JsonSerializer.Deserialize(b.Span, TfbJsonContext.Default.Camt053Message)?.Entries.Count
                        : TfbSerializers.ReadStxSourceGen<Camt053Message>(b.Span)?.Entries.Count;
                    if (count != 10) throw new InvalidOperationException($"MVC {mode} camt053-10 failed.");
                }).ConfigureAwait(false);

                Console.WriteLine($"  [PASS] MVC mode '{mode}' (/mvc/hello, /mvc/camt053-10).");
            }).ConfigureAwait(false);
        }
    }

    private static async Task<List<HttpBenchRow>> RunHttpMiddlewareSuiteAsync(
        string? serverCpus,
        int[] sweepConnections,
        int[] ladderConnections,
        int warmupMs,
        int durationMs)
    {
        var rows = new List<HttpBenchRow>();
        (string Payload, int TxCount, string Engine, string Path)[] coreSweep =
        [
            ("hello-32", 1, "stj-sourcegen", "/json"),
            ("hello-32", 1, "stj-writer", "/json-writer"),
            ("hello-32", 1, "stj-sourcegen-async", "/json-async"),
            ("hello-32", 1, "stx-sourcegen", "/xml-stx"),
            ("hello-32", 1, "stx-writer", "/xml-stx-writer"),
            ("hello-32", 1, "stx-sourcegen-async", "/xml-stx-async"),
            ("hello-51", 1, "stx-sourcegen", "/xml-stx-elem"),
            ("hello-32", 1, "bcl-xml", "/xml-bcl"),
        ];

        (string Payload, int TxCount, string Engine, string Path)[] ladder =
        [
            ("hello-32", 1, "stj-reflection", "/json-reflection"),
            ("hello-32", 1, "stx-reflection", "/xml-stx-reflection"),
            ("hello-51", 1, "bcl-dcs", "/xml-dcs"),
            ("queries-20", 20, "stx-sourcegen", "/queries/xml"),
            ("queries-20", 20, "stj-sourcegen", "/queries/json"),
            ("queries-20", 20, "bcl-xml", "/queries/bcl"),
            ("fortunes", 13, "stx-sourcegen", "/fortunes/xml"),
            ("fortunes", 13, "stj-sourcegen", "/fortunes/json"),
            ("fortunes", 13, "bcl-xml", "/fortunes/bcl"),
            ("camt053-1", 1, "stx-sourcegen", "/camt053/1/xml"),
            ("camt053-1", 1, "stj-sourcegen", "/camt053/1/json"),
            ("camt053-1", 1, "bcl-xml", "/camt053/1/bcl"),
            ("camt053-10", 10, "stx-sourcegen", "/camt053/10/xml"),
            ("camt053-10", 10, "stj-sourcegen", "/camt053/10/json"),
            ("camt053-10", 10, "bcl-xml", "/camt053/10/bcl"),
            ("pain001-10", 10, "stx-sourcegen", "/pain001/10/xml"),
            ("pain001-10", 10, "stj-sourcegen", "/pain001/10/json"),
            ("pain001-10", 10, "bcl-xml", "/pain001/10/bcl"),
        ];

        await WithChildServerAsync("none", serverCpus, async port =>
        {
            foreach (int c in sweepConnections)
            {
                Console.WriteLine($"[http-sweep] Benchmarking {coreSweep.Length} core TFB hello endpoints at c={c} ({warmupMs} ms warmup, {durationMs} ms measure)...");
                foreach ((string payload, int txCount, string engine, string path) in coreSweep)
                {
                    rows.Add(await HttpLoadGenerator.MeasureAsync(port, "http-sweep", payload, txCount, engine, path, c, warmupMs, durationMs).ConfigureAwait(false));
                }
            }

            foreach (int c in ladderConnections)
            {
                Console.WriteLine($"[http-ladder] Benchmarking {ladder.Length} ladder endpoints at c={c} ({warmupMs} ms warmup, {durationMs} ms measure)...");
                foreach ((string payload, int txCount, string engine, string path) in ladder)
                {
                    rows.Add(await HttpLoadGenerator.MeasureAsync(port, "http-ladder", payload, txCount, engine, path, c, warmupMs, durationMs).ConfigureAwait(false));
                }
            }
        }).ConfigureAwait(false);

        return rows;
    }

    private static async Task<List<HttpBenchRow>> RunMvcSuiteAsync(string? serverCpus, int[] connectionsList, int warmupMs, int durationMs)
    {
        var rows = new List<HttpBenchRow>();
        foreach (string mode in new[] { "stx-sourcegen", "stj-sourcegen", "bcl-xml" })
        {
            await WithChildServerAsync(mode, serverCpus, async port =>
            {
                foreach (int c in connectionsList)
                {
                    Console.WriteLine($"[http-mvc] Benchmarking mode '{mode}' at c={c} ({warmupMs} ms warmup, {durationMs} ms measure)...");
                    rows.Add(await HttpLoadGenerator.MeasureAsync(port, "http-mvc", "hello-32", 1, mode, "/mvc/hello", c, warmupMs, durationMs).ConfigureAwait(false));
                    rows.Add(await HttpLoadGenerator.MeasureAsync(port, "http-mvc", "camt053-10", 10, mode, "/mvc/camt053-10", c, warmupMs, durationMs).ConfigureAwait(false));
                }
            }).ConfigureAwait(false);
        }
        return rows;
    }

    private static async Task WithChildServerAsync(string mvcMode, string? serverCpus, Func<int, Task> action)
    {
        string dll = Assembly.GetExecutingAssembly().Location;
        ProcessStartInfo psi;
        if (!string.IsNullOrWhiteSpace(serverCpus))
        {
            psi = new ProcessStartInfo("taskset")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(serverCpus);
            psi.ArgumentList.Add("dotnet");
        }
        else
        {
            psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
        }
        if (Environment.GetEnvironmentVariable("DOTNET_gcServer") is null)
        {
            psi.Environment["DOTNET_gcServer"] = "1";
        }
        psi.ArgumentList.Add(dll);
        psi.ArgumentList.Add("--child-server");
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add("0");
        psi.ArgumentList.Add("--mvc-mode");
        psi.ArgumentList.Add(mvcMode);

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start child Kestrel server.");
        try
        {
            string? readyLine = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            if (readyLine is null || !readyLine.StartsWith("READY ", StringComparison.Ordinal))
            {
                string err = await proc.StandardError.ReadToEndAsync().ConfigureAwait(false);
                throw new InvalidOperationException($"Child server failed to start (mvcMode={mvcMode}): {readyLine} | stderr: {err}");
            }
            int port = int.Parse(readyLine["READY ".Length..].Trim(), CultureInfo.InvariantCulture);
            await action(port).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                proc.StandardInput.Close();
            }
            catch (IOException)
            {
            }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                proc.Kill(entireProcessTree: true);
            }
        }
    }

    private static void PrintInProcTable(List<InProcRow> rows)
    {
        Console.WriteLine();
        Console.WriteLine("SECTION | PAYLOAD | ENGINE | THR | WIRE_B | MEAN_NS | OPS/S | TX/S | MIB/S | B/OP | G0/G1/G2");
        foreach (InProcRow r in rows)
        {
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0} | {1} | {2} | {3} | {4} | {5:F1} | {6:N0} | {7:N0} | {8:F1} | {9:F0} | {10}/{11}/{12}",
                r.Section, r.Payload, r.Engine, r.Threads, r.WireBytes, r.MeanNs, r.OpsPerSec, r.TxPerSec, r.MiBPerSec, r.BytesPerOp, r.Gen0, r.Gen1, r.Gen2));
        }
        Console.WriteLine();
    }

    private static void PrintHttpTable(List<HttpBenchRow> rows)
    {
        Console.WriteLine();
        Console.WriteLine("SECTION | PAYLOAD | ENGINE | CONNS | WIRE_B | REQ/S | TX/S | MIB/S | P50/P95/P99_MS | SRV_B/REQ | SRV_G0/G1/G2 | RSS_MIB");
        foreach (HttpBenchRow r in rows)
        {
            string srvBytes = double.IsNaN(r.ServerBytesPerReq)
                ? "INVALID"
                : r.ServerBytesPerReq.ToString("F0", CultureInfo.InvariantCulture);
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0} | {1} | {2} | {3} | {4} | {5:N0} | {6:N0} | {7:F1} | {8:F2}/{9:F2}/{10:F2} | {11} | {12}/{13}/{14} | {15:F1}",
                r.Section, r.Payload, r.Engine, r.Connections, r.WireBytes, r.ReqPerSec, r.TxPerSec, r.MiBPerSec,
                r.P50Ms, r.P95Ms, r.P99Ms, srvBytes, r.ServerGen0, r.ServerGen1, r.ServerGen2, r.ServerRssMiB));
        }
        Console.WriteLine();
    }

    private static void WriteCsv(string path, List<InProcRow> inProcRows, List<HttpBenchRow> httpRows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("runtime,section,payload,tx_count,engine,concurrency,wire_bytes,mean_ns,ops_per_s,tx_per_s,mib_per_s,bytes_per_op,p50_ms,p95_ms,p99_ms,gen0,gen1,gen2,rss_mib");
        foreach (InProcRow r in inProcRows)
        {
            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},{7:F2},{8:F1},{9:F1},{10:F2},{11:F1},,,,{12},{13},{14},",
                Environment.Version, r.Section, r.Payload, r.TxCount, r.Engine, r.Threads, r.WireBytes, r.MeanNs,
                r.OpsPerSec, r.TxPerSec, r.MiBPerSec, r.BytesPerOp, r.Gen0, r.Gen1, r.Gen2));
        }
        foreach (HttpBenchRow r in httpRows)
        {
            string srvBytes = double.IsNaN(r.ServerBytesPerReq)
                ? string.Empty
                : r.ServerBytesPerReq.ToString("F1", CultureInfo.InvariantCulture);
            sb.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0},{1},{2},{3},{4},{5},{6},,{7:F1},{8:F1},{9:F2},{10},{11:F3},{12:F3},{13:F3},{14},{15},{16},{17:F1}",
                Environment.Version, r.Section, r.Payload, r.TxCount, r.Engine, r.Connections, r.WireBytes,
                r.ReqPerSec, r.TxPerSec, r.MiBPerSec, srvBytes, r.P50Ms, r.P95Ms, r.P99Ms,
                r.ServerGen0, r.ServerGen1, r.ServerGen2, r.ServerRssMiB));
        }
        File.WriteAllText(path, sb.ToString());
    }
}
