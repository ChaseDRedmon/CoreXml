# R4 Directory compatibility measurements

The [streaming bridge](../../../../../src/System.Text.Xml.Json/README.md#fhir-r4-directory)
now handles search metadata, organization contacts with names and multiple telecom
entries, and endpoint availability periods. A separate nested-extension example
keeps the old array and Boolean coverage when the fixtures change. Tests use the
source XML to distinguish the earlier model from the
[corrected Directory contracts](https://github.com/ChaseDRedmon/System.Text.Xml/pull/647).
The HTTP object control uses populated primitives from these two search fixtures.
It rejects a missing primitive value when writing. It is not a general-purpose
FHIR JSON serializer.

## Results

Three processes per fixture each measured three windows per cell on .NET 10.0.8
and SDK 11.0.101 with four logical CPUs and workstation GC. Each fixture has
126,432 timed requests over loopback HTTP/2. [The measured medians](results.csv)
include latency, time to first client read and collection counts. Allocations
cover the client and server together. The p95 column is the median of window
p95s. Read [the earlier study](../README.md) for warmup selection and limits.

| Fixture | Entries | Direction | Direct B/req | Objects B/req | Direct req/s | Objects req/s |
| --- | ---: | --- | ---: | ---: | ---: | ---: |
| Earlier | 50 | XML → JSON | 23,955 | 277,212 | 1,289.80 | 956.01 |
| Earlier | 50 | JSON → XML | 11,952 | 284,886 | 1,746.14 | 1,558.21 |
| Earlier | 500 | XML → JSON | 55,056 | 2,651,962 | 145.05 | 107.31 |
| Earlier | 500 | JSON → XML | 28,184 | 2,766,906 | 188.21 | 175.43 |
| Corrected | 50 | XML → JSON | 26,711 | 463,836 | 1,003.96 | 684.37 |
| Corrected | 50 | JSON → XML | 12,904 | 486,160 | 1,222.78 | 1,147.43 |
| Corrected | 500 | XML → JSON | 73,310 | 4,515,690 | 106.99 | 73.85 |
| Corrected | 500 | JSON → XML | 53,039 | 4,779,670 | 136.17 | 113.31 |

Within each fixture, the direct bridge allocated less and processed more
requests per second for all four workloads. The corrected 500-entry XML
request is 1,342,205 bytes versus 861,846 in the earlier workload. The
contracts and field counts differ. Comparing those two rates does not isolate
a library performance change. Both routes produced identical JSON. The XML
comparison checks expanded names, attribute values and ordered content.
The direct 500-entry XML output used 1,322,898 bytes on the corrected fixture.
The object route used 1,342,205.

## Reproduction

[Original inputs and measurements](old) use commit
`1e66ced6877db890c98a2c9ae654ab91c3926209`. The [updated run](updated) used a
local merge of `885657763fef1bd4b7a18862fa36d26d0f3d9e45` with that bridge
commit. The resulting tree was `cdea2defe5e61e582aa0e91a29767e0a0884dc3e`.
The local merge ID in the CSVs is machine-specific. Reproduce from those two
published parents using `git merge-tree --write-tree` and check the tree ID.
All seven reviewed changes replayed in both directions with only
`docs/PERFORMANCE.md` shared. Each tree passed 374 focused tests across Debug
and Release, both build and package checks, 16 HTTP preflight cases and the
Release CLI tests.

In an isolated worktree at either source, run the two JSON test projects in
`tests` before building `benchmarks/System.Text.Xml.IntegrationBenchmarks`.
The [harness](../../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/FhirTranscodeBenchmarks.cs)
uses 1,250 warmups then 3,000 requests per 50-entry window, and 256 warmups
then 512 requests per 500-entry window.

```bash
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1
export DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
out=$(mktemp -d)
app=System.Text.Xml.IntegrationBenchmarks
file=benchmarks/$app/bin/Release/net10.0/$app.dll
taskset -c 2-5 dotnet "$file" --fhir-transcode --verify
for i in 1 2 3; do
    taskset -c 2-5 dotnet "$file" --fhir-transcode --csv "$out/$i.csv" \
        --commit "$(git rev-parse HEAD)" > "$out/$i.log"
done
```

To check the published evidence from this directory, run
`python3 -I -B compare.py | cmp - results.csv`. The verifier checks the raw
log and CSV pairs, counts and wire lengths against each fixture separately.
