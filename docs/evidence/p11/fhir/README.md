# FHIR R4 directory conversion over HTTP/2

For #535, compare the [directory bridge](../../../../src/System.Text.Xml.Json.AspNetCore) against a two-step object conversion on identical synthetic Sequoia requests. The direct path reduced total allocated bytes per request by 91–99% across the four workloads. The largest throughput improvement was on 500-entry XML input. With 500-entry JSON input, the direct path also had a **higher p95** despite its higher throughput.

## Steady measurements at `a2e797a`

Each value is the median of nine windows, three per fresh process (`n`, `o` and `p`). Latencies are medians of window p95s. The collection counts include older generations in younger generation counts. Bytes and collections include both ends of the connection.

| Entries | Conversion | Route | B/request | Requests/s | p95 ms | Gen 0/1/2 per 1,000 |
|---:|---|---|---:|---:|---:|---:|
|50|XML → JSON|Direct|23,953|1,236.49|0.979|1.33 / 0 / 0|
|50|XML → JSON|Objects|277,195|940.08|1.276|16.33 / 0 / 0|
|50|JSON → XML|Direct|11,915|1,665.85|0.694|0.67 / 0 / 0|
|50|JSON → XML|Objects|284,856|1,496.45|0.856|17 / 16.33 / 0|
|500|XML → JSON|Direct|55,015|144.76|7.503|1.95 / 0 / 0|
|500|XML → JSON|Objects|2,651,906|104.49|11.668|158.20 / 111.33 / 0|
|500|JSON → XML|Direct|27,993|181.81|8.952|0 / 0 / 0|
|500|JSON → XML|Objects|2,766,843|171.09|7.967|164.06 / 119.14 / 0|

[Harness](../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/FhirTranscodeBenchmarks.cs) on Linux x64, Ryzen 9 5900X, SDK 11.0.101, .NET 10.0.8 Release, workstation GC and tiered PGO. One outstanding request at a time on loopback Kestrel with a 2 MiB HTTP/2 stream receive window. This tests request conversion and response consumption. It does not predict concurrent service capacity. The object endpoint uses generated System.Text.Xml metadata and System.Text.Json with [fixture-specific options](../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/DirectoryJsonOptions.cs). The direct endpoint also handles negotiation. Both consume the live request and response pipes.

Input XML was 86,353 or 861,846 bytes. JSON was 68,519 or 684,037 bytes. Preflight checked JSON byte equality and XML structure, including expanded names, attributes and child order. Direct XML output was slightly smaller (84,772 or 846,090 bytes versus 86,353 or 861,846). Every timed response was compared byte for byte with its route's verified output. The timer includes request creation, transport, conversion and reading to EOF. [Metrics](../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/BenchmarkMetrics.cs) use process-wide `GC.GetTotalAllocatedBytes(true)` and collection deltas after warmup and forced collection. Neither measures retained bytes or native memory.

## Warmup and controls

The early protocol warmed for 60 requests then measured 200 for 50 entries. For 500 entries it warmed for 24 then measured 60. At `8bb900a` the median first, second and third windows for direct 50-entry XML input across five processes were 431, 1,054 and 1,041 requests/s. The final protocol warmed for 1,250 and 256 requests respectively and measured 3,000 and 512 per window. With unchanged product code the corresponding speeds were 1,220, 1,321 and 1,322. This shows warmup sensitivity. The measurements do not isolate a JIT mechanism. The second trial in each process runs objects first. All trials appear in [data](data), including slow and high-allocation observations.

| Commit | HTTP file keys | Change | Direct B/request | Direct requests/s |
|---|---|---|---:|---:|
|`a1452a2`|a|Initial 500-entry JSON → XML|1,197,395|79.55|
|`9ee28bc`|b|Write primitive values in UTF-8|205,616|109.97|
|`b6d61fd`|c–g|Length-delimited nested tokens and UTF-8 extension URLs|45,340|183.54|
|`8bb900a`|i–m|Stream adapter change, unchanged Kestrel pipes|28,188|186.94|
|`a2e797a`|n–p|Longer protocol|27,993|181.81|

These are exploratory medians with different repeat counts. In particular, the last library change only adjusts adapters the caller gets by passing a Stream. Kestrel supplies its own pipes. Its allocation ranges overlapped widely at `b6d61fd` (27,629–119,339 B/request) and `8bb900a` (27,489–144,764). Do not attribute the change between those HTTP medians to the adapter.

Independent 500-entry [controls](data/controls.txt) use a reused in-memory destination and the default 1 MiB staging limit. Profile keys `e`, `f`, `h` and `i` refer respectively to the first four commits above. They are separate from the HTTP file keys.

| Profile | Span B/op | Stream B/op | String allocation ticks at `Utf8XmlWriter.AttributeUtf8`, span / stream |
|---|---:|---:|---:|
|e|1,171,784|1,522,080|1,266 / 1,597|
|f|162,560|512,850|174 / 512|
|h|2,224|352,533|0 / 0|
|i|2,224|8,888|0 / 0|

GC allocation ticks sample the **whole probe**, including fixture construction and warmup. The fixture constructs FHIR objects at startup. The measurements isolate conversion after setup. The [IL reference check](../../../../tests/System.Text.Xml.Json.AspNetCore.Tests/DirectoryTests.cs) guards against direct use of fixture models, XML and JSON document trees in the bridge and transcoder. The [profile](../../../../src/System.Text.Xml.Json/README.md#fhir-r4-directory) uses bounded UTF-8 token buffers, including one entry and a pending window. It still allocates parser and pipe state.

A [separate sweep](data/stream-options.txt) changes only the output adapter's minimum segment size, checking bytes against the span output. At 500 entries the median fell from 352,526 B/op at 4 KiB to 8,960 at 16 KiB and 4,456 at 64 KiB. The default uses 16 KiB on this reverse Stream path for limits of at least 16 KiB to keep the minimum rental modest. Caller-owned pipes keep their own policy.

## Reproduce

Use a clean checkout at the desired revision. The HTTP command below runs one fresh process per file. The recorded final runs used CPUs 2–5. Select available cores on another machine. Keep timing separate from profiling and other builds.

```bash
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
app=benchmarks/System.Text.Xml.IntegrationBenchmarks
bin="$app/bin/Release/net10.0"
dll="$bin/System.Text.Xml.IntegrationBenchmarks.dll"
out=$(mktemp -d)
dotnet build "$app" -c Release
sha256sum "$bin"/*.dll >"$out/binaries.sha256"
dotnet "$dll" --fhir-transcode --verify
for key in n o p; do
  taskset -c 2,3,4,5 dotnet "$dll" --fhir-transcode --csv "$out/$key.csv" --commit "$(git rev-parse HEAD)" >"$out/$key.log"
done
sha256sum --quiet --check "$out/binaries.sha256"
```

From this revision run `python3 -I -B docs/evidence/p11/fhir/summary.py` to check the stored hashes, receipts and 163,872 measured responses in 360 rows. For separate probes, use `bash docs/evidence/p11/fhir/profile.sh "$bin" "$out/profile" 6` with dotnet-trace on PATH. Supply the desired revision's build directory. This command retains full traces locally. The repository contains CPU reports, allocation histograms and assembly hashes. Sampling is statistical. The probes have been whitespace-formatted for publication.

Run `bash docs/evidence/p11/fhir/consumer.sh "$out/consumer"` with the Linux Native AOT prerequisites to test package consumption in Debug and Release and execute a trimmed and a native Release consumer. It uses a synthetic Organization through the bridge on a DefaultHttpContext. Its XML and JSON document checks run outside the converter. This small consumer only exercises the specified profile and hosting path.
