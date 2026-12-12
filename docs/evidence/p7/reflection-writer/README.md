# Required attributes in reflection writers

[Issue #648](https://github.com/ChaseDRedmon/System.Text.Xml/issues/648) came from measuring
the corrected synthetic FHIR R4 Directory in [#647](https://github.com/ChaseDRedmon/System.Text.Xml/pull/647).
It introduced a required extension URL deep in the graph and increased the response size.
To isolate the serializer, this study holds the corrected fixture and benchmark binaries
constant. Each stage changes only `System.Text.Xml.dll` within each runtime and harness.
See the [per-stage DLL manifests](bins/) and [order log](raw/status).

| Stage | Core revision | What the comparison isolates |
| --- | --- | --- |
| Before | [8856577](https://github.com/ChaseDRedmon/System.Text.Xml/commit/885657763fef1bd4b7a18862fa36d26d0f3d9e45) | Directory fixture with source for the core identical to `f11b2b4` |
| Binding | [4122049](https://github.com/ChaseDRedmon/System.Text.Xml/commit/41220499dc39180fa5a1416496dbc869c197215a) | The changes in #635 and its ancestors, including capture-free derived-type lookup |
| After | [e80166d](https://github.com/ChaseDRedmon/System.Text.Xml/commit/e80166d8265a7cb0d41d0362c85ef6fea2d62ced) | The additional reflection write changes in #648 |

### Where the bytes came from

The original general writer captured the current object while looking up a registered
derived type. This incurred a compiler-generated closure even for ordinary leaves.
The earlier binding change already moved that lookup to `FindDerivedContract`.

One required attribute also disqualified the whole graph from reflection write plans.
Eligible unqualified required scalar attributes now participate in the plan. Each required
value is checked in write order. Required false and zero survive default omission, and a
missing value still fails. A plan containing these checks avoids speculative sizing and
buffered shortcuts that could change getter, cancellation or partial-output behavior.
Unsupported shapes, including required elements and qualified attributes, retain the general
path. A derived `List<T>` can supply its own enumeration order. The optimized routes respect
that enumerator and dispose it instead of silently indexing the base storage.

The [direct control](Probe/Program.cs) compares two 1,024-leaf contracts with identical
23,569-byte XML. Only the second requires the URL. A second switch forces general dispatch
via `UseXsiTypeDiscriminator`. None of these test graphs needs a discriminator. The same
document hash must appear across options, writers, runtimes, stages and order. Each operation
checks the output length, with full byte comparisons at the end of warmup and measurement.

| .NET 11.0.1 PipeWriter, median B/op | Before | Binding | After |
| --- | ---: | ---: | ---: |
| Optional URL, default | 104 | 80 | 80 |
| Required URL, general | 26,264 | 1,640 | 1,640 |
| Required URL, default | 26,266 | 1,640 | 80 |
| Directory 500, general | 1,113,312 | 306,649 | 306,648 |
| Directory 500, default | 1,113,312 | 306,648 | 22,104 |

The forced required writer saves 24,624 B/op at the binding stage. The additional 1,560
B/op saving occurs only with the default writer in this control. [All 64 direct rows](direct.csv)
cover Stream, owned bytes, async Stream and PipeWriter on .NET 10.0.8 and 11.0.1.
Owned-byte results include their arrays. A single logical CPU ran the direct probe with
one processor advertised to the runtime. Both orders used the same count per case and
at least 10 warmups. The direct probe forces collection before each measured interval.
Time includes the final byte comparison in the owned-array case. Treat two orders as
an allocation check with limited timing precision.

### Kestrel and HttpClient

The [42 pipeline comparisons](kestrel.csv) retain native, reflection and source generation.
The table selects reflection and rounds managed bytes to whole units. Each cell contains
**B/request and requests/s**. GET includes response serialization and a full drain.
POST also sends, parses and binds a complete request. The 500 and 5,000 responses are
1,342,205 and 13,442,515 bytes on both library routes. The native response adds 99 bytes.

| Runtime | Operation | Before | Binding | After |
| --- | --- | ---: | ---: | ---: |
| 10.0.8 | GET 500 | 1,215,888 / 37.05 | 409,232 / 38.75 | 53,973 / 131.75 |
| 10.0.8 | GET 5,000 | 12,052,674 / 3.7 | 3,988,175 / 3.9 | 463,307 / 13.5 |
| 10.0.8 | POST 5,000 | 51,600,048 / 2.3 | 43,530,324 / 2.4 | 40,006,356 / 4.6 |
| 11.0.1 | GET 500 | 1,134,513 / 45.45 | 327,885 / 45.4 | 44,098 / 131.65 |
| 11.0.1 | GET 5,000 | 11,240,373 / 4.5 | 3,176,114 / 4.6 | 378,442 / 15.5 |
| 11.0.1 | POST 5,000 | 50,544,061 / 2.6 | 42,478,844 / 2.7 | 39,680,706 / 4.85 |

All six permutations of the three stages ran sequentially on each runtime. Each point
is the median of six per-process measurements at concurrency one. On .NET 11 the final
5,000-entry GET allocation range was 378,022–385,398 B/request, down from
11,240,342–11,242,542. The median fell 96.6% from the first stage and 88.1% from #635.
The median Gen 0 count per thousand of those GETs went from 600 to 100 to zero. Each
large GET trial has just ten measured requests, so a zero count says little about
sustained GC pressure. The same POST still uses 39.68 MB/request. Per-process rates,
latency percentiles and collection counts are in the [raw CSVs](raw/). The in-process
client, server, and transport all contribute. Applications with many concurrent requests,
remote networks, and different GC settings can behave differently.

The .NET 11 final large GET still allocated 103,439 B/request more via reflection
than native. Source generation remained the lowest allocation and highest throughput
of these three modes in this workload.

| .NET 11.0.1, 5,000 entries | GET B/request | GET requests/s | POST B/request | POST requests/s |
| --- | ---: | ---: | ---: | ---: |
| Native | 275,003 | 9.25 | 46,925,346 | 2.1 |
| Reflection | 378,442 | 15.5 | 39,680,706 | 4.85 |
| Source generation | 138,346 | 43.5 | 39,177,665 | 6.95 |

### Does a slower short trial persist after warmup?

The mixed suite above runs native, reflection and generated hosts in sequence. For the
generated 5,000-entry GET, the median rate fell from 53.95 to 43.55 requests/s on .NET 10
and from 58.7 to 43.5 on .NET 11 between the binding and after stages. All six .NET 11
comparisons went in that direction. There are only three warmups and ten measurements of
this operation. The earlier workloads also change the state of the process.

The [isolated check](warm/Host/Program.cs) uses the same loaded fixture, generated formatter,
Kestrel host, drain method, and metric collector for this GET. Six pairs of processes at
each runtime alternated AB and BA. Each process verified the wire, ran a short 3+10 check,
warmed another 128 times and recorded five intervals of 40, then verified the wire again.
The same 13,442,515-byte response hash appeared in all 24 processes. Each interval starts
after the metric collector's forced GC. The early check omits the preceding suite workloads.

| Runtime | Stage | Early requests/s | Warm requests/s | Range of process medians | Warm B/request |
| --- | --- | ---: | ---: | ---: | ---: |
| 10.0.8 | Binding | 26.86 | 78.14 | 77.39–78.81 | 211,385 |
| 10.0.8 | After | 27.51 | 78.67 | 78.18–79.30 | 211,270 |
| 11.0.1 | Binding | 31.75 | 73.77 | 71.14–75.44 | 137,299 |
| 11.0.1 | After | 30.85 | 73.86 | 70.97–76.29 | 137,382 |

Warm rates and allocations use the median of the [six process medians](warm/trials.csv)
on each side. The [five intervals](warm/intervals.csv) in one process share its JIT,
GC and connection history. The short-run throughput loss did not persist here. On .NET 11
the 83 B/request median increase is within the observed spread. This check changes both
host order and warmup, so it cannot attribute the difference exclusively to tiered compilation.
The [configuration digests](warm/config.sha256) cover the original dependency and runtime
settings, which match between stages for each framework. Raw exports include the processor
count, wire hash and hashes of the four loaded project assemblies.

### Allocation samples

The [trace reader](Trace/Program.cs) groups allocation ticks with the recursive
`WriteElementStreamingAsync` writer or its compiler-generated `MoveNext` on the
stack. The [12 trace summaries](samples.csv) cover separate, untimed processes.
A tick with a matching frame is a sample at that call stack. It does not establish
the number of objects, the exact allocating instruction, or bytes per request.

| Kestrel | All ticks | Under recursive writer | All closure types | Original 24-byte closure | Enumerators |
| --- | ---: | ---: | ---: | ---: | ---: |
| .NET 10 before | 33,796 | 4,497 | 3,023 | 3,023 | 1,002 |
| .NET 10 binding | 30,704 | 1,459 | 1 | 0 | 956 |
| .NET 10 after | 30,414 | 0 | 0 | 0 | 0 |
| .NET 11 before | 33,395 | 4,229 | 3,045 | 3,045 | 969 |
| .NET 11 binding | 30,367 | 1,199 | 1 | 0 | 979 |
| .NET 11 after | 30,315 | 0 | 0 | 0 | 0 |

The application samples cover all three modes, warmup and validation. The final
Kestrel run took the eligible writer path. Zero matching ticks under the general
writer cannot rule out allocations elsewhere. The direct controls continue to
exercise the forced general path. All traces reported zero lost events.

### Correctness and reproduction

The [gate records](checks/) cover 488 focused and 38,126 full passing test executions,
with both configurations and runtimes. The two solutions built separately. Another 932
executions checked the combined Directory and writer tree. All 60 captured XML files for
both configurations, both runtimes, three modes and five scenarios matched the original
[Directory captures](https://github.com/ChaseDRedmon/System.Text.Xml/tree/0cd6a21d0b798fdc4ae710f5475c9ba2182bc5a7/docs/evidence/p15/directory)
byte for byte. The [capture manifest](checks/wire.sha256) covers the 50-entry GET and
POST plus three Organization shapes. The large pipeline rows separately check lengths.
The direct controls compare the actual bytes on the 50 and 500 fixtures.

To regenerate the summaries from committed exports, run these commands in this directory
using Python 3.11+ with assertions enabled.

```bash
set -eu
out=$(mktemp -d)
sha256sum -c --quiet records.sha256 harness.sha256 probe.sha256
python3 -I -B report.py bins raw "$out/replayed"
for f in direct.csv kestrel.csv samples.csv; do cmp "$f" "$out/replayed/$f"; done
(cd warm && sha256sum -c --quiet records.sha256 warm.sha256)
python3 -I -B warm/report.py warm/data "$out/replayed-warm"
for f in intervals.csv trials.csv; do cmp "warm/$f" "$out/replayed-warm/$f"; done
```

The original host used Linux x64, SDK 11.0.101, workstation GC, tiering, dynamic PGO,
ReadyToRun, and [dotnet-trace](bins/trace.version). To measure again use three clean
checkouts named by `$FIXTURE`, `$BINDING` and `$AFTER` at the exact revisions above.
Rebuild all three. For the second fixture host, use the same temporary retarget as
[#647](https://github.com/ChaseDRedmon/System.Text.Xml/blob/0cd6a21d0b798fdc4ae710f5475c9ba2182bc5a7/docs/evidence/p15/directory/measure.sh).
The example uses Bash, GNU sed, logical CPU 2 for the direct probes, and the same
temporary directory as the replay example.

```bash
set -euo pipefail
app=System.Text.Xml.IntegrationBenchmarks
dotnet build "$FIXTURE/benchmarks/$app" -c Release
for repo in "$BINDING" "$AFTER"; do dotnet build "$repo/src/System.Text.Xml" -c Release; done
mkdir "$out/net11"
git -C "$FIXTURE" archive HEAD src benchmarks Directory.Build.props Directory.Build.targets .editorconfig global.json |
    tar -xf - -C "$out/net11"
for project in "$out/net11"/benchmarks/{$app,System.Text.Xml.Healthcare.Contracts}/*.csproj; do
    sed -i 's|<TargetFramework>net10.0</TargetFramework>|<TargetFramework>net11.0</TargetFramework>\n    <Features>$(Features);runtime-async=on</Features>|' "$project"
done
dotnet build "$out/net11/benchmarks/$app" -c Release
bash stage.sh "$FIXTURE" "$out/net11" "$BINDING" "$AFTER" "$out/bins"
bash measure.sh "$out/bins" "$out/raw" 2
python3 -I -B report.py "$out/bins" "$out/raw" "$out/fresh"
bash warm/run.sh "$out/bins" "$out/warm"
python3 -I -B warm/report.py "$out/warm" "$out/fresh-warm"
```

[Staging](stage.sh) checks the identities of both core source baselines, compares DLL
manifests after substitution, and requires three different cores. [Measurement](measure.sh)
runs the six wire verifications first within their runtime groups, validates DLL manifests
before and after trials and separates EventPipe captures. [Analysis](report.py) validates
the order, matrices, wire hashes, counts and trace summaries. The 48 timed processes
performed 44,160 direct operations and 61,128 integration operations. Compiled binaries
and raw traces stay outside Git. Their digests and the per-trace exports are retained.
