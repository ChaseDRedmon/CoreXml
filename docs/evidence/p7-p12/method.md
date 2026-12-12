# Reproducing the P7 and P12 comparisons

## Inputs

Use Linux x64 with SDK 11.0.101, Microsoft.NETCore.App and Microsoft.AspNetCore.App 10.0.8 and 11.0.1. The host ran Linux 7.3.6 on a Ryzen 9 5900X, 12 cores, 24 logical processors, performance governor. All inputs were synthetic. No external services participated. Use separate, empty output directories for each execution. Keep failed attempts.

The [revisions and results](README.md) identify each measured tree. The original P9 CSVs and P4-R3 DefaultJob summaries remain in the [parent evidence folder](../). The fresh runs used these runtime settings.

```bash
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1
export DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
```

### Full ASP.NET Core, CoreWCF and healthcare pipelines

We ran the in-tree integration harness in Release. The .NET 10 build uses the existing benchmark targets. For .NET 11 we exported the same revision to an empty directory and changed just the integration and healthcare benchmark host targets to `net11.0` with `runtime-async=on`. The shipping projects already have .NET 11 targets. For the earlier product baseline (`f41d716`) we used the benchmark files from `f11b2b4` on both runtimes to hold the CLI and FHIR reporting fixes constant. No retargeted files go back into the product.

Run this from the repository for each product revision. Set `rev` to the full commit, `bench` to the same commit except for the earlier baseline, and `out` to a new absolute directory. If you reconstructed the candidate, the new local commit ID can differ even when the tree is identical.

```bash
set -euo pipefail
mkdir "$out"
app=System.Text.Xml.IntegrationBenchmarks
for n in 10 11; do
  dir="$out/net$n"
  mkdir "$dir"
  git archive "$rev" src Directory.Build.props Directory.Build.targets .editorconfig global.json | tar -x -C "$dir"
  git archive "$bench" benchmarks | tar -x -C "$dir"
  (
    cd "$dir"
    if [[ "$n" == 11 ]]; then
      for project in benchmarks/{"$app",System.Text.Xml.Healthcare.Contracts}/*.csproj; do
        sed -i 's|<TargetFramework>net10.0</TargetFramework>|<TargetFramework>net11.0</TargetFramework>\n    <Features>$(Features);runtime-async=on</Features>|' "$project"
      done
    fi
    dotnet build "benchmarks/$app" -c Release
    dll="benchmarks/$app/bin/Release/net$n.0/$app.dll"
    dotnet "$dll" --e2e-verify
    for rep in 1 2 3; do
      for suite in healthcare aspnetcore corewcf; do
        dotnet "$dll" --run-all --suite "$suite" --commit "$(printf %.7s "$rev")" \
          --csv "$out/e2e-$n-$rep-$suite.csv"
      done
    done
  )
done
```

* Each process performs the harness's configured warmup at the target concurrency. There are 69 healthcare, 30 MVC and 15 CoreWCF rows per repetition, each including the three serializer modes. The three repetitions give 684 rows per fresh stage across both runtimes.
* Each comparison matches suite, workload, operation, concurrency and serializer mode. Payload lengths and request counts must agree. Each fresh summary takes medians independently for each metric. Throughput and allocation also include minima and maxima across the three runs. A median of reported p99s describes those runs. Pooling individual latencies would answer a different question.
* Throughput is completed requests divided by elapsed time. For each process the client and server share the measured managed allocation counter (`GC.GetTotalAllocatedBytes(true)`). Response time, header latency and process peak have different scopes. Read peak RSS only for cases with an independent RSS child. A zero in the original RSS column indicates missing evidence. FHIR `sync-50` includes the client and deserialization. Native buffers its input, while the library uses `GetFromXmlAsync`. We leave its unobserved response size, throughput in MiB/s and header timing blank, including in the normalized P9 comparison.
* Native, reflection and source generation each have different costs. Ratios divide each measured mode by its own runtime's matching native control. The aggregate gives each workload equal weight by taking a geometric mean of the ratios. A run-to-run change can reflect the host or native control. Counts of higher observed medians do not establish statistical significance.

### Microbenchmarks

Use the stock .NET 10 benchmark project in the selected clean checkout. The revision and wire receipts come from the project and the BenchmarkDotNet child. Keep the child's core binary and verify its SHA-256 against the preflight. The following example uses an absolute, new `out` directory. Run each command on an otherwise idle machine.

```bash
project=benchmarks/System.Text.Xml.Benchmarks
mkdir "$out"
dotnet build "$project" -c Release
host="$project/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll"
for flag in verify-only verify-generated-utf8 bdn-verify cold-flat-verify cold-nested-verify nested-retention-verify token-peak-verify; do
  dotnet "$host" "--$flag"
done
for probe in cold-flat cold-nested nested-retention token-peak-memory; do
  taskset -c 2 python3 -I -B "$project/run-$probe.py" --output "$out/$probe"
done
taskset -c 2 dotnet run --project "$project" -c Release --no-build -- \
  --bdn --filter '*' --noOverwrite --keepFiles --buildTimeout 600 --artifacts "$out/bdn" \
  --warmupCount 24 --iterationCount 24 --iterationTime 250 --outliers DontRemove
taskset -c 2 dotnet run --project "$project" -c Release --no-build -- \
  --bdn --filter 'P4Performance.FlatBench.*' 'P4Performance.BorrowedFlatBench.*' \
  --noOverwrite --keepFiles --buildTimeout 600 --artifacts "$out/default"
```

The full suite uses BenchmarkDotNet 0.15.8. For every case we verified 24 workload warmups and 24 measurements, and kept the first and last four medians to show movement. These timings are descriptive. The flat comparison uses the unmodified `DefaultJob`. Our predeclared diagnostic rule repeats a whole flat family once if any case retains fewer than 12 measurements or has sample SD/mean above 5%. The initial measurement remains the reported result. A timing outside these bounds or with more than 5% drift in the relevant native control is inconclusive. Do not compare custom-job timing to historical DefaultJob as an acceptance test.

The auxiliary evidence covers the four fresh-process probes plus the string, token, write-cost and generated write-cost loops. For the latter run `--write-cost` and `--generated-write-cost` once per repetition, three repetitions in total. Run `--tokens --calibrated SIZE OP` for `tiny`, `medium` and `large` and the four `native-write`, `public-write`, `native-read` and `public-read` operations. Rotate the first operation by one position each repetition. The separate untimed controls use `--tokens 100` and the default host argument `1000`. Keep each operation's own unit. A fresh-process observation includes initialization costs.

The experimental token harness change in #591 caches the callback once per document. The old harness allocated a delegate for every event. Its allocation delta belongs to the benchmark. P4-R3 also predates the token projection change in #498. Wire identity alone does not imply identical projection work.

### HTTP charset and memory studies

Use the two source snapshots under [probes](probes/). Copy each project outside the repository so it has no inherited build settings. Set `inputs` to an absolute folder with the generator DLL at its root and a `net10.0` and `net11.0` subfolder. Each subfolder holds `System.Text.Xml.dll`, `System.Net.Http.Xml.dll` and `System.Text.Xml.Healthcare.Contracts.dll` from the corresponding integration build. The probes verify the active assemblies and never require a remote host. The `old` / `new` argument selects the expected output prefix. It does not select library code.

```bash
dotnet build HttpStudy/HttpStudy.csproj -c Release -p:Inputs="$inputs"
dotnet build StreamStudy/StreamStudy.csproj -c Release -p:Inputs="$inputs"
taskset -c 2 dotnet HttpStudy/bin/Release/net11.0/HttpStudy.dll read-chunked iso-8859-1 new generated 1048576
taskset -c 2 dotnet HttpStudy/bin/Release/net11.0/HttpStudy.dll write-async utf-16le new directory 500
taskset -c 2 dotnet StreamStudy/bin/Release/net11.0/StreamStudy.dll items utf-16be new 1048576 scalar
```

* **Warm operations.** Run `HttpStudy` in a fresh process per row, using the operation, charset, stage, mode and size. A size of 50 or 500 is an entry count for the directory fixture. Other sizes are bytes before a transport preamble. The HTTP media type is `application/xml`. Tests with other charsets exercise general XML transport. They do not recommend changing FHIR's UTF-8 wire encoding.
* **Allocation accounting.** Each measured operation must complete inline. Use a calling-thread allocation counter over five batches, after verification and up to 12 warmups. Each batch has 32 operations for 4 KiB or 50 entries, three for 1 MiB and four for 500 entries. Known-length inputs use `ByteArrayContent`. Fragmented reads use an unseekable source returning at most 997 bytes. The memory sink is reused. Report the median of the five per-operation batch averages. GC counts are deltas across all batches. Larger generations contribute to the younger generation counts. Do not sum the three columns.
* **Suspending I/O.** Run `StreamStudy` per row with its action, charset, stage, size and mode. Each process primes a 4 KiB document, then measures one real suspension trial. The source synthesizes repeated items. The sink hashes bytes incrementally. Neither needs a document-sized wire buffer. We compare the entire payload hash with an independent construction and check the BOM separately. Process-wide managed bytes include continuations and bookkeeping. Sampled managed heap, process high-water mark and high-water growth measure different things. Sampling at I/O boundaries can miss a transient peak. A pool can lower allocations while retaining storage.
* **First item.** The source blocks further delivery during the first-item probe and records bytes and EOF observations. A non-UTF-8 response must be validated through the end before any scalar is returned. Report initial latency alongside bytes consumed. A single first-item observation is descriptive.
* **Attribution.** The isolated columns swap only the HTTP library, keeping the probe, generated contracts and core fixed at `f11b2b4`. The main comparison uses every change together. For allocation stacks we used `dotnet-trace collect --profile gc-verbose`, one process per case at 50 and 500 entries, and selected CLR allocation ticks for objects at least 85,000 bytes. Attribution requires the matching caller stack. File loading and precomputing the expected body may also allocate large arrays. Allocation ticks are samples and include startup and warmup. They provide attribution alongside exact byte counters.
* **Container sensitivity.** The pressure sweep holds physical affinity at CPU 2 while varying `DOTNET_PROCESSOR_COUNT` over 1, 2, 4, 8 and 24. At one advertised processor an additional trial raises `DOTNET_SYSTEM_BUFFERS_SHAREDARRAYPOOL_MAXARRAYSPERPARTITION` from the default test setting of 32 to 1,024. These are diagnostics of pooling behavior. They do not simulate concurrent traffic on 24 cores. The separate constrained trial for #593 and the 64 KiB direct SOAP loop use a 128 MiB managed heap limit. A heap limit does not cap the entire process.
