# XML and JSON conversion measurements

[Benchmark source](../../../../benchmarks/System.Text.Xml.Json.Benchmarks/Program.cs) and [supported mapping](../../../../src/System.Text.Xml.Json/README.md). Each direction starts with the same UTF-8 input. The two-step path uses the generated XML and JSON serializers and builds a typed object graph between them. The direct path uses a reusable compiled mapping and reads tokens without constructing those objects. Output storage is reused. The two-step XML output uses a MemoryStream while the direct path writes to a buffer writer. Setup verifies identical JSON and validates XML via generated deserialization before timing. This experiment measures synchronous in-memory conversion, excluding mapping compilation, networking and asynchronous backpressure.

## Measurements

[Summary and collection counts](data/summary.csv) and [960 workload results](data/iterations.csv) cover three revisions, 16 cases each. The following table uses **mean microseconds per document** and managed B/op at `c866343`.

| Records | XML → JSON via objects µs | Direct µs | Objects B/op | Direct B/op | JSON → XML via objects µs | Direct µs | Objects B/op | Direct B/op |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 0.753 | 1.501 | 448 | 1,952 | 1.640 | 0.910 | 808 | 1,344 |
| 50 | 28.184 | 17.958 | 10,888 | 1,952 | 39.446 | 21.402 | 11,912 | 1,344 |
| 500 | 277.220 | 243.557 | 108,088 | 1,954 | 326.016 | 236.670 | 112,752 | 1,344 |
| 5,000 | 2,892.604 | 1,935.111 | 1,080,088 | 1,952 | 3,884.069 | 2,213.106 | 1,171,756 | 1,344 |

For 5,000 records (778,075 XML bytes, 613,079 JSON bytes), direct conversion cut mean time by 33.1% and 43.0% respectively. Allocation fell by 99.82% and 99.89%. There were no collections in the direct MemoryDiagnoser runs at this size. Each two-step case collected Gen 0 three times and Gen 1 twice over 48 operations. Counts in the CSV come from the diagnostic passes, separate from the timing iterations.

One record costs more managed memory in both directions and XML → JSON is slower. Session setup and per-depth state remain. Large individual values, deep nesting, pipe segmentation and convention grouping can require additional storage. Timing also varies considerably in some cases. For example, the 500-record direct XML → JSON standard deviation was 71.2 µs. Consult the median and standard deviation before extrapolating.

## What changed

| Revision | Direct XML → JSON at 5,000 | Direct JSON → XML at 5,000 |
| --- | ---: | ---: |
| `80e263d` original token loop | 11.350 ms, 2,896 B | 5.685 ms, 1,344 B |
| `8be96ef` prevalidated scalar element names | 3.197 ms, 1,952 B | 3.907 ms, 1,386 B |
| `c866343` adjacent items, ordered scalar properties, short escaped writes | 1.935 ms, 1,952 B | 2.213 ms, 1,344 B |

Use the same-revision object path as the control. Changes in scheduling or JIT state can move both paths between runs. The reader only consumes a complete simple child in a plain namespace scope. Fragmented markup, namespace declarations, attributes, changes of order and mixed content use the normal path. Tests cover each byte split, duplicate and required fields, escaped and invalid input, depth and output limits.

## Reproduce

Linux x64 on a Ryzen 9 5900X, performance governor, one pinned logical CPU, SDK 11.0.101, .NET 10.0.8, BenchmarkDotNet 0.15.8. Each job used 16 warmup iterations, 20 measured iterations targeting 250 ms, and retained outliers. The [extractor](summarize.py) uses BenchmarkDotNet's overhead-adjusted workload results. Substitute an available CPU as needed.

```sh
app=benchmarks/System.Text.Xml.Json.Benchmarks
out=$(mktemp -d)
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
dotnet run --project "$app" -c Release -- --verify
taskset -c 2 dotnet run --project "$app" -c Release --no-build -- --filter '*' \
    --artifacts "$out/artifacts" --warmupCount 16 --iterationCount 20 --iterationTime 250 \
    --outliers DontRemove --exporters json
python3 -I -B docs/evidence/p11/transcode/summarize.py "$out/result" \
    "$(git rev-parse HEAD)=$out/artifacts/results/TranscodeBench-report-full-compressed.json"
```

## Deployed consumer

The [consumer](JsonConsumer/Program.cs) throws if a mapped constructor runs. It verifies a 25,000-entry generated shape using spans, pipes and streams, then checks a convention-mode mixed-content example. The JIT runs on 10.0.8 and trimmed and Native AOT executions on 10.0.16 each processed 2,375,046 bytes of XML and 1,675,029 bytes of JSON. Only these exercised paths are covered. Run `bash docs/evidence/p11/transcode/consumer.sh /tmp/new-transcode-probe` on Linux x64 with the repository’s .NET 11 SDK (11.0.101 here), the .NET 10 runtime, Native AOT build prerequisites and `unzip` installed.
