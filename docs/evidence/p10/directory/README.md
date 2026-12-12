# Directory responses over Kestrel, .NET 11

These are isolated, repeated GETs of synthetic FHIR XML over loopback. No personal data or production server is involved. The results measure delivery of an existing snapshot. They exclude refresh frequency, dictionary distribution, downstream decompression and client object creation. Neither the fixture's repetition nor loopback bandwidth predicts an arbitrary directory's compression ratio or capacity.

## Reproduce and check

Use the SDK from `global.json` (11.0.101 here), .NET 11.0.1, Linux x64, workstation GC, Ryzen 9 5900X, four logical CPUs (2–5), and Release. Start from a clean checkout of the desired row's `revision`. Run from the repository root. The reporter and receipts are in the documentation commit after the measurements.

```bash
set -euo pipefail
app=benchmarks/System.Text.Xml.IntegrationBenchmarks
out=$(mktemp -d)
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
dotnet build "$app" -c Release -m:3 -p:EnableNet11Benchmarks=true
bin="$app/bin/Release/net11.0"
dll="$bin/System.Text.Xml.IntegrationBenchmarks.dll"
sha256sum "$bin"/*.dll > "$out/assemblies.sha256"
dotnet "$dll" --e2e-verify --suite zstd
taskset -c 2-5 dotnet "$dll" --run-all --suite zstd --csv "$out/results.csv" --commit "$(git rev-parse HEAD)" | tee "$out/run.log"
sha256sum --check --quiet "$out/assemblies.sha256"
python3 -I -B "$app/verify_zstd.py" --log "$out/run.log" --csv "$out/results.csv"
```

Run the following checks from the repository root of the documentation checkout, which contains the report and trace helpers. The wire receipts are the 18 parent checks per experiment. The assembly receipts record the local builds, whose paths and inputs can affect binary hashes.

```bash
(cd docs/evidence && sha256sum --check p10-*.csv.sha256)
python3 -I -B docs/evidence/p10/directory/report.py
```

The parent serializes a source-generated reference for 500, 5,000 and 50,000 entries. It checks response headers and decodes each representation, comparing every byte and final length against the reference. It compares stored frames directly with the HTTP payload, verifies the dictionary header, checks a middleware compression control and exercises rejection of an unnegotiated dictionary. Each measured child hashes its own first response and checks lengths on every subsequent response. The process contains both client and server. Automatic client decompression is disabled.

* `live` uses the generated context and `HttpResponse.BodyWriter`. `stream` serializes through `ZstandardPipeWriter`. `frames` copies separate stored Zstandard frames with no dictionary. `identity` incrementally decodes these frames on the server.
* `dcz` uses 32 KiB of raw prior data with a matching `Available-Dictionary` and a 40-byte header. `trained` uses a 32 KiB trained dictionary under private agreement, `application/zstd` and an explicit identifier. [RFC 9842](https://www.rfc-editor.org/rfc/rfc9842.html) defines the HTTP format. The trained experiment has no `dcz` label. The synthetic training sample IDs are disjoint. The experiment assumes controlled peers with dictionary access, and does not implement browser policy or a distribution service.

Each mode/size/trial has a new process. The order rotates by two modes per trial. One client drains responses sequentially. Warmup lasts at least 500 ms, measurement at least two seconds. Both require at least 32/8/3 responses respectively. Each summary column uses the median of three trials. The script sums collection counts, which cover different numbers of requests. Process CPU time, `GC.GetTotalAllocatedBytes(true)` deltas and collections include both ends and asynchronous framework work. Heap bytes are measured after forced collection before timing. Linux VmHWM includes process startup, data construction, dictionary preparation, JIT, warmup and measurement. Wire bytes count response entities only. Logical throughput uses original XML size. Rates at high compression can exceed physical link bandwidth.

## Optimization experiments

| CSV and revision | Measured requests | 50k frames req/s | B/GET | 50k identity B/GET |
|---|---:|---:|---:|---:|
| [initial](../../p10-initial.csv) `f51079f` | 135,040 | 61.754 | 61,915 | 1,225,192 |
| [large hints](../../p10-large-hints.csv) `993a05a` | 145,763 | 50.081 | 764,976 | 1,993,069 |
| [selected](../../p10-directory.csv) `5bd3658` | 135,011 | 60.865 | 57,188 | 1,140,099 |
| [length](../../p10-length.csv) `b79e8e6` | 156,361 | 69.959 | 132,947 | 1,258,740 |

The selected revision awaits `PipeWriter.FlushAsync` directly and checks the result synchronously, preserving cancellation and closed-reader handling. Separate `dotnet-trace collect --profile gc-verbose` samples of 50k entries saw 33 frame-copy and 13 identity allocations of a 120-byte store flush state machine in the initial version and none in any later experiment. Sampling cannot establish exact counts or attribute entire deltas. The ordinary store on a synchronous sink is a different case.

Larger 64 KiB hints alongside the flush change increased costs under Kestrel backpressure. The final code keeps the old hints. Providing a known Content-Length for stored responses in a separate endpoint experiment improved frame throughput but more than doubled bytes allocated per 50k frame response. The selected code restores the original HTTP framing. The largest allocation advantage is reusing the snapshot. The smaller change from the initial to selected store is noisy and reverses on some smaller responses.

From the same documentation checkout, reproduce sampled traces separately using the matching build and CSV. Set `bin` and `out` to absolute paths from the measured checkout. Supply an unused destination and a local CPU range, with `dotnet-trace` and the .NET 11 SDK available. TraceEvent is pinned in `Trace/Trace.csproj`.

```bash
bash docs/evidence/p10/directory/trace.sh "$bin" "$out/results.csv" "$out/traces" 6-9
```
