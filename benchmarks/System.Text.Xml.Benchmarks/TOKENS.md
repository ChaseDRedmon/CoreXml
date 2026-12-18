# Equivalent UTF-8 token probe (#9 / #155)

> **Historical note:** Built today under repository SDK `11.0.101` (`global.json`, `net10.0` default or `net11.0` with `EnableNet11Benchmarks=true`). The P4 tables below (`SDK10.0.300` / `.NET10.0.8`) are retained point-in-time observations; see [../../docs/PERFORMANCE.md](../../docs/PERFORMANCE.md) for current `P22`/`P25`/`P29` measurements.

## BenchmarkDotNet namespace-aware token matrix (#157)

The separate `P4Performance.NamespaceTokenBench` family in `--bdn` uses the
public `Utf8XmlReader`, `Utf8XmlWriter` and
`Utf8XmlStreamWriter`, and genuine
native `System.Xml.XmlReader`/`XmlWriter` (no serializer or Core bridge). Five
namespace-aware, escaped Unicode fixtures have 2/160/10,000/40,000/100,000 repeated items,
253/17,317/1,080,037/4,320,037/10,800,037 UTF-8 bytes, and
15/963/60,003/240,003/600,003 ordered events. Root binding,
qualified element/attribute names, namespace declaration, text/reference values,
empty full ends and expanded namespaces are checked against independent literals.
All seven operations per fixture materialize equivalent owned `byte[]` or complete
ordered `Token[]`; preflight verifies exact bytes/events and input preservation.
Event hashes encode four NUL-separated UTF-8 fields (kind, name, value, URI)
per event; XML cannot contain NUL. Setup verifies fixed wire and event SHA-256
pins derived independently from the literal/event oracle (not measured output).
The two multi-MiB fixtures retain 3,920,075/9,800,075 UTF-16 event-output units
and 139,357/348,389 caller-owned segments, within the existing byte/event/output
limits; no increased quota or alternate scanning path.

- Write: synchronous native MemoryStream and public IBufferWriter-backed output,
  plus public async `Utf8XmlStreamWriter` over a new operation-local MemoryStream.
  All three include construction, completion/disposal as applicable and returned
  array copy; identical literal bytes. The async route serially awaits every token
  operation, `CompleteAsync` then explicit `FlushAsync`, with a fixed 4096-byte
  stage. Setup checks the actual returned bytes and repeats the same writer path
  on a separate tracking sink, verifying staged/completed byte counts, exactly one
  async flush (no extra implicit or sync flush), borrowed-open ownership and full
  output. Tracking is outside timing. The native baseline is synchronous; the
  public async route measures completed-memory transport and API overhead, not
  native async parity, physical I/O or an incomplete await.
- In `ReadStream`, both readers project events from an operation-local MemoryStream.
  The public reader starts with a 4,096-byte rental, preserves incomplete input
  between reads and checks the consumed byte count. Both check EOF and borrowed
  stream ownership, dispose their own stream and return a complete event array.
- The historical `ReadPush` category now runs a pull reader over one span or a
  caller-owned sequence of stable 31-byte segments. Both consume all bytes and
  capture a single list callback per document, including the final flush (#588).
  Segment construction stays outside timing. The span is the comparator for
  the sequence. Native remains the comparator for stream reads and writes.

The token projection changed in #498. Historical P4 rows include a different
event representation. Compare sequence allocations on the same projector and
include the returned event array in the measurement.

```sh
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --bdn --filter 'P4Performance.NamespaceTokenBench.*' --job Dry --noOverwrite --keepFiles
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --bdn --filter 'P4Performance.NamespaceTokenBench.*' --noOverwrite --keepFiles
```

BDN `MemoryDiagnoser` and full JSON record warmed elapsed means/variation and
allocated B/op, not peak heap; the throughput companion uses actual document bytes.
All 35 cases in this size ladder return whole owned results, not bounded-memory
streaming. No physical I/O, suspended transport, isolated ASCII or peak-memory
claim for this ladder. Byte vs character quota machinery is not identical; fixtures stay within
both admitted profiles. The calibrated legacy probe below is unchanged, a distinct
namespace-free workload and not directly comparable to these timings.

### Multi-MiB actual observations

Measured benchmark source `2d1c2e6b1ddd7946d54a84f72506af90aae0c2d1`, tree
`98c231437a3ce23c1746e0a4a5fadcca95a433c3`. BDN 0.15.8 DefaultJob, SDK10.0.300 /
.NET10.0.8, Ryzen 5900X Linux x64, CPU2, concurrent workstation GC; observed child
settings TieredCompilation=1, TieredPGO=1, QuickJit=1, QuickJitForLoops=0,
ReadyToRun=1. Two fixed new fixture sizes, all 12 actual cases with exact
independent preflights; no measurement of prior sizes in this window. Mean
elapsed ms ± BDN 99.9% CI half-width, actual document-byte MiB/s, managed B/op:

| Items | Route | Mean ms ± error | MiB/s | B/op |
|---:|---|---:|---:|---:|
| 40,000 | Native owned write | 10.464 ± 0.199 | 393.719 | 16,909,519 |
| 40,000 | Public owned write | 30.252 ± 0.467 | 136.186 | 21,098,820 |
| 40,000 | Native stream read | 54.466 ± 1.071 | 75.642 | 26,303,224 |
| 40,000 | Public stream read | 69.816 ± 1.370 | 59.011 | 35,966,931 |
| 40,000 | Public span read | 59.680 ± 0.735 | 69.034 | 26,276,675 |
| 40,000 | Public sequence read | 64.712 ± 1.267 | 63.665 | 26,276,672 |
| 100,000 | Native owned write | 23.336 ± 0.334 | 441.362 | 35,976,032 |
| 100,000 | Public owned write | 72.896 ± 1.372 | 141.294 | 44,356,024 |
| 100,000 | Native stream read | 134.585 ± 2.638 | 76.530 | 72,005,832 |
| 100,000 | Public stream read | 152.611 ± 0.823 | 67.490 | 86,188,792 |
| 100,000 | Public span read | 147.660 ± 2.384 | 69.753 | 71,979,496 |
| 100,000 | Public sequence read | 152.599 ± 1.827 | 67.495 | 71,979,496 |

Public/native matched elapsed ratios are 2.891/3.124 for owned writes and
1.282/1.134 for complete stream reads. Sequence/span push ratios are 1.084/1.033,
not comparisons to native stream. Raw private evidence
`/var/tmp/stx-p4-token-large-ladder01-evidence/` retains actual child/compile pins,
full JSON/CSV/Markdown, all raw observations including BDN outlier removals,
13–54 retained Result samples per case, GC counts, and independently checked
throughput rows. CPU affinity and explicitly configured runtime settings do not
establish controlled hardware or per-method JIT promotion. No peak memory,
physical transport, optimization gain, or release-regression threshold claim.

### Completed-memory async Stream write observations

Measured benchmark source `9d36753cee0f78e48f5f79256b284bafee7c526d`, tree
`d25ddba75142c605e883b3533011c3f20b7375ff`. BDN 0.15.8 DefaultJob, SDK10.0.300 /
.NET10.0.8, Ryzen 5900X Linux x64 CPU2, concurrent workstation GC; observed child
settings TieredCompilation=1, TieredPGO=1, QuickJit=1, QuickJitForLoops=0,
ReadyToRun=1. All ten fresh matched native synchronous/public async Stream write
cases, using the same five independent positive fixtures and whole owned results.
Mean elapsed µs ± BDN 99.9% CI half-width, actual-byte MiB/s and managed B/op:

| Items | Route | Mean µs ± error | MiB/s | B/op |
|---:|---|---:|---:|---:|
| 2 | Native synchronous | 0.893 ± 0.011 | 270.172 | 8,248 |
| 2 | Public async Stream | 2.770 ± 0.025 | 87.089 | 6,248 |
| 160 | Native synchronous | 33.394 ± 0.614 | 494.543 | 68,136 |
| 160 | Public async Stream | 142.874 ± 0.490 | 115.590 | 88,504 |
| 10,000 | Native synchronous | 2,428.326 ± 36.416 | 424.162 | 4,229,118 |
| 10,000 | Public async Stream | 9,416.649 ± 82.303 | 109.381 | 5,280,916 |
| 40,000 | Native synchronous | 10,058.351 ± 145.778 | 409.601 | 16,909,516 |
| 40,000 | Public async Stream | 37,150.118 ± 174.155 | 110.899 | 21,103,096 |
| 100,000 | Native synchronous | 22,808.495 ± 120.232 | 451.574 | 35,975,963 |
| 100,000 | Public async Stream | 91,516.375 ± 854.150 | 112.545 | 44,360,336 |

Fresh public/native elapsed ratios (quotient of retained means) are
3.102/4.278/3.878/3.693/4.012; allocation ratios are
0.758/1.299/1.249/1.248/1.233. Raw private evidence
`/var/tmp/stx-p4-token-stream-write01-evidence/` retains full JSON/CSV/Markdown,
12–16 retained Result samples per case, GC counts and outlier removals,
actual byte/lifecycle preflights, compiler/PE/PDB/runtime pins and independently
recomputed throughput. One launch per case, fixed benchmark order, configured
runtime settings (not demonstrated per-method Tier1/PGO) and CPU affinity do not
establish controlled hardware. These are descriptive complete-operation costs,
not historical speedups, native async parity, physical I/O, suspended transport,
peak heap or release-budget acceptance.

### Synthetic single-suspension async token write pair

`SuspendedTokenWriteBench` is a separate fixed-size family (two cases, one
preflight), using the existing positive 160-item / 17,317-byte / 963-event
fixture. Both routes use the same preallocated reusable `SingleSuspensionStream`
(async-only memory overload; no synchronous or legacy array fallback). Reset the
sink, construct the writer, serially await equivalent token writes and explicit
flush. The public writer uses its 4096-byte stage and `CompleteAsync`; the native
`XmlWriter` uses `Async=true`, the same encoding/names/escaping settings and
awaited full-document writer disposal, including its additional flushes. The
first naturally emitted nonempty destination transfer remains pending until the
controller observes the whole operation incomplete and releases it once. Both
operation and release settle before copying a new complete owned byte array.
Setup repeats each route twice from a dirty sink, requires the independent fixed
literal bytes/hash, exact counts/settlement, distinct owned output, position/length,
borrowed-open ownership, one public async flush and consistent native flushes.
Timed work includes sink reset, construction, actual gate/controller releases and
ThreadPool scheduling, both complete writer lifecycles and full result copy. No
forced mid-document flush, synchronously blocking writer or extra artificial
per-token delay. This is a synthetic one-suspension memory transport measurement,
not physical transport/backpressure, matched transfer boundaries, isolated await
cost or bounded heap. Do not treat the earlier operation-local MemoryStream
measurements as matched peers for this reused-sink family.

Measured benchmark source `892ccd12782889fb60915108ef00ba60a40587d2`, tree
`df1b5b667630fb09c7bcf263b9a1aaefa31e2625`. SDK10.0.300/.NET10.0.8,
BDN0.15.8 DefaultJob, Ryzen 5900X Linux x64 CPU2, concurrent workstation GC;
observed child settings TieredCompilation=1, TieredPGO=1, QuickJit=1,
QuickJitForLoops=0, ReadyToRun=1. Both actual native/public routes qualified
on the unmodified memory-only async carrier. All four setup repetitions per
child verified the exact literal, one observed suspension/release and whole
settlement/ownership; native explicit flush plus awaited disposal produced three
async flushes, public one. Official runtime v10.0.8 source confirms the native
memory overload and disposal path; actual readiness, not source inference alone,
establishes the peer. Mean elapsed µs ± BDN 99.9% CI half-width:

| Route | Mean µs ± error | Documents/s | MiB/s | B/op |
|---|---:|---:|---:|---:|
| Native async | 56.698 ± 1.101 | 17,637.387 | 291.278 | 85,280 |
| Public async | 137.066 ± 1.196 | 7,295.771 | 120.488 | 23,632 |

Public/native quotient of retained means is 2.417; allocation ratio 0.277.
Native/public retained Result samples 32/13, with seven/two BDN outliers removed;
raw private evidence `/var/tmp/stx-p4-token-suspended-write01-evidence/` retains
full raw measurements, actual fixture/child/compiler/runtime pins and
independently recomputed throughput/GC. One launch per case, fixed order,
configured (not proven per-method) tiering and CPU affinity do not establish
controlled hardware. Single-core synthetic scheduling costs are included, not
physical I/O/backpressure, peak memory, CPU-only costs or an optimization claim.

### Synthetic single-suspension async token read pair

`SuspendedTokenReadBench` adds two cases / one preflight at the same fixed
160-item / 17,317-byte / 963-event fixture. It reuses the exact independent literal
and ordered event construction/hash. Each operation rewinds and arms the same
reusable read-only memory input, constructs a fresh reader, naturally observes
the first nonempty memory read incomplete, releases once and awaits the entire
operation and release settlement. Native `XmlReader` with `Async=true` uses
awaited `ReadAsync` and `GetValueAsync`, ordinary attribute navigation only after
settled reads, same ordered expanded-name event projection and EOF; public
`Utf8XmlStreamReader` awaits every batch through null and checks processed and
completed bytes. Both dispose their reader, not the borrowed input, and return
complete independently owned `Token[]`. Setup repeats each route twice from a
nonzero initial position and checks exact full event equality, input preservation,
retained distinct arrays, observed suspension/settlement, physical EOF of the
synthetic memory input, exact consumption and borrowed-open/read-only ownership.
The strict carrier rejects synchronous or legacy-array I/O. Actual readiness is
required for the genuine native async peer; the existing native sync and public
complete token methods remain unchanged. Timed work includes reset, scheduling,
controller, full projection/materialization and reader disposal. Not a comparison
to the earlier operation-local MemoryStream routes, real I/O/backpressure,
isolated await cost or bounded-memory read.

Measured benchmark source `0d4f79884294d035fc23526206dc52b7cb332472`, tree
`d47211747a606142b418525a2074be5b873c65d2`. SDK10.0.300/.NET10.0.8,
BDN0.15.8 DefaultJob, Ryzen 5900X Linux x64 CPU2, concurrent workstation GC;
observed child settings TieredCompilation=1, TieredPGO=1, QuickJit=1,
QuickJitForLoops=0, ReadyToRun=1. Both actual native/public routes passed the
unchanged strict memory-only async carrier with all four setup repetitions and
both literal/event pins. Official runtime v10.0.8 source supports the native
memory ReadAsync path; no fallback was needed in actual execution. Native
`GetValueAsync` costs are included: this is the genuine async value-retrieval
route, not a comparison against every possible optimized native alternative.
Mean elapsed µs ± BDN 99.9% CI half-width:

| Route | Mean µs ± error | MiB/s | B/op |
|---|---:|---:|---:|
| Native async | 217.139 ± 3.760 | 76.056 | 419,243 |
| Public async | 185.366 ± 1.484 | 89.093 | 148,320 |

Public/native quotient of retained means is 0.854; allocation ratio 0.354.
Native/public retained Result samples 34/14, with seven/one BDN outliers removed.
Raw private evidence `/var/tmp/stx-p4-token-suspended-read01-evidence/` retains
all measurements, actual fixture/child/compiler/runtime pins and independently
recomputed statistics/GC/throughput. One launch per case, fixed order, configured
runtime settings (not proven per-method optimization) and CPU affinity do not
establish controlled hardware. These are descriptive scheduling-inclusive complete
read results, not general native superiority, historical speedup, real backpressure,
bounded heap or release-budget acceptance.

### Incremental token read process peak memory (#157)

The separate `--token-peak` probe validates every ordered event against the same
independent literal iterator without accumulating the complete event array.
Native `XmlReader` and public `Utf8XmlStreamReader` both consume the same
read-only, sequential FileStream (4096-byte buffer; public reader buffer 4096),
with complete EOF, exact consumption and borrowed-open ownership. This does not
replace any of the materialized BDN cases or prove bounded parser retention.
The two fixed fixtures are 40,000 and 100,000 items. `--token-peak-prepare`
constructs and verifies the literal/event pins outside observed children, writes
a new file only; the runner pins actual file bytes before and after each read.
`--token-peak-verify` exercises all four incremental routes in memory, without
peak measurements. All actual file-read children validate the full event sequence.

After a reviewed clean Release build (no implicit build or restore):

```sh
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --token-peak-verify
python3 benchmarks/System.Text.Xml.Benchmarks/run-token-peak-memory.py --output /absolute/new/private-evidence-directory
```

The Linux runner launches three fresh processes per size/route, in rotated order,
with one complete read each (12 observations, no warmups), a bounded child timeout,
raw child/exit/process receipts and external build/fixture/assembly endpoint pins.
It uses direct child `wait4` `ru_maxrss` in KiB, not GNU time or sampled memory.
Report absolute whole-process resident high-water, including launch, runtime/JIT,
managed/native resident memory, stacks, mappings and receipt emission. No subtraction
of baseline maxima, exact managed live-heap peak, physical disk throughput or
controlled cache/transport claim. BDN B/op and post-GC retention are different metrics.
The [performance documentation](../../docs/PERFORMANCE.md) (with the historical P4 warm summary in [p4-final-warm-summary.csv](../../docs/evidence/p4-final-warm-summary.csv))
records the actual observations on the measured revision. This is
finite descriptive process RSS evidence, not controlled release acceptance.

## Legacy namespace-free probe

Historical source-only addition; not executed or approved as a performance gate by
its source author. After the coordinator's separate Release build, invoke the built application directly
(no build/restore implicit in these commands):

```sh
# Preflight all three fixtures; no warmup or measurements.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens --verify-only
# Bounded tiny-only smoke measurement, independent of the old serializer suite.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens --tiny 10
# All finite sizes, six rotated rounds; default count is 100, maximum 10000.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens 100
```

Keep stdout JSON and stderr separately in a new evidence directory for each invocation;
retain failures. No command above was executed by the source author. Debug builds reject
measurements but permit verify-only. The original serializer mode is unchanged.

## Opt-in calibrated single-case sampling

The commands above retain the original probe unchanged. The separate mode accepts exactly
one fixture (`tiny`, `medium`, `large`) and one operation (`public-read`, `native-read`,
`public-write`, `native-write`), optionally followed by `--verify-only`. No counts, mixed
probe flags, defaults or multiple selections are accepted:

```sh
# Run first; validates the selected fixture's four equivalent operations and negative controls.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens --calibrated tiny public-read --verify-only
# Only after successful preflight and coordinator authorization:
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens --calibrated tiny public-read
```

Verify-only emits empty Calibration/Trials arrays and null timing/allocation summaries;
it performs no warmup. Measurement also validates before warming and after sampling,
using the existing fixtures, operations and literal oracles without modification.
Only the selected operation warms (1000 invocations), then calibration starts at one
iteration and doubles until an **observed** batch lasts at least 250 ms. Its count is
frozen for 15 measured batches. Calibration and measurements are separate raw Trial
arrays: counts, ticks, thread allocated bytes and process-wide GC collection deltas.
No outliers are removed. Median and nearest-rank p95 summarize per-document ns and bytes;
ticks convert using the emitted Stopwatch frequency. BatchCoefficientOfVariation is the
sample standard deviation divided by mean per-document latency (not percent).

Calibration is not a promise that every subsequent batch lasts 250 ms: tiering, GC and
host noise can change speed. CalibrationObservedMs and MeasuredBatchesBelowTarget expose
this distinction. Retain all samples; investigate short batches and variability rather
than treating the target as proof of stability. CV above 0.05 is inconclusive under the
proposed protocol, not a passing performance result. No confidence interval or automatic
acceptance decision is produced.

Bounds are 10,000,000 iterations per batch, 25 calibration attempts, 10 seconds per
batch and 120 seconds for the run (including validation and warmup). Failure throws and
produces no successful JSON. Deadline checks occur after every timed operation and are
included in timings; warmup checks the run deadline after every invocation. These are
cooperative bounds, not interruption of synchronous operations or serialization. The
external runner must enforce a hard process timeout and retain stderr/exit/partial output.
There is no allocation-volume cap. Do not interpret a timeout as a usable sample.

The JSON records runtime/OS/architecture, processor count, process ID, GC mode and timer
frequency, fixture hashes and sampling bounds. The external runner records source/head,
SDK, CPU model, power/affinity/tiering settings, UTC start/end and exact invocation; no
environment variables or identity/credential profiles are read by this mode. It owns at
least three fresh processes and rotating comparison order, with one case per child.
This implementation does not launch processes or establish cross-process independence.

The contingent historical experimental source baseline remains the separate immutable
`9429a937b37d82389e94e58e0e46cb966dbdf46f` comparison in `docs/UTF8-TOKENS.md`.
This mode does not execute, modify or substitute for that baseline. It covers only warm
base-profile contiguous public/native reads/writes, not all modes of the proposed protocol.
No commands in this section have been executed by the source author; fresh independent
review and coordinator-authorized runtime checks remain required.

## Frozen work and checks

`TokenBenchmarks.Create` is the independent literal wire/event oracle, not output from
either measured implementation. Retain this source, its exact Git revision/diff, command,
runtime/SDK, host/CPU, power/affinity/tiering/GC settings and emitted JSON together before
using results. Generator has no random seed: parameters are 2, 160 and 10000 identical
item/empty pairs. JSON reports actual byte sizes, SHA-256 of UTF-8 wire, event count and
SHA-256 of the JSON-serialized expected ordered Token array. Preserve those fixture
identities across comparison revisions; do not regenerate different oracles to improve results.

Wire is strict BOMless UTF-8, no declaration, namespaces, lexical nodes, indentation or
inter-element whitespace. Attribute order is fixed. Ampersand, less-than and attribute
quote are escaped; CR and attribute LF/tab use uppercase hexadecimal references.
Text LF remains literal. Supplementary Unicode is literal UTF-8. Empty elements use
explicit `<empty></empty>` in both writers (public empty Text call/native FullEndElement),
never comparison-only whitespace/empty-tag normalization. Both readers see identical
bytes, decode references and consume to final EOF. Native attributes are traversed in
wire order. Both return owned public Token arrays; native traversal materializes the same
start/attribute/text/end representation, including synthetic ends for short empty syntax.

Every output is compared byte-for-byte or by full ordered Token equality against the
independent oracle before ANY warmup and again after measurement. Deliberate byte,
value and order mismatches must reject. Hashes, comparisons and JSON serialization occur
outside timed loops. Native DTDs/resolution are disabled. Public defaults retain finite
reader limits; writer limits are depth64/name1024/attributes256/document67108864 bytes.
Native has character checking/document conformance and a 67108864 character quota;
its quota units and namespace processing are not identical policy machinery. This is
common supported grammar work, not adversarial-policy equivalence.

Per-document costs include fresh construction, buffers and owned results. Public writer
uses ArrayBufferWriter; native requires MemoryStream plus XmlWriter flush/dispose. Both
copy to byte[]. Public reader feeds one final span; native reads a borrowed byte-backed
MemoryStream. These required wrappers are included, not subtracted. In the original probe each operation warms
1000 times. Six rounds rotate order; larger-case counts divide the requested count by
10/100 with a minimum of one. KeepAlive consumes every result. Raw trials retain count,
Stopwatch ticks, managed thread allocations and GC collection deltas; medians report
ns/document and B/document, without suppressing outliers.

## Limits

Neither mode establishes the complete proposed `docs/UTF8-TOKENS.md` performance protocol.
Only the opt-in mode implements observed 250ms calibration and 15 measured batches;
the original probe does neither. Neither mode provides three fresh processes,
cold timing, segmented sequences, stream adapters,
namespace/lexical strata, deep/many-attribute coverage, historical experimental-baseline
execution, confidence intervals, variability adjudication or migration/optimization
threshold enforcement is provided. Repeating commands does not itself establish those
gates. Large-case warmup can be expensive; use `--tiny` for a bounded smoke invocation.
Managed thread counters omit native allocation; GC deltas are process-wide. No isolation,
zero-copy, serializer replacement, throughput superiority, backend adoption, certification,
package consumption or AOT claim follows. A fresh review and coordinator-authorized runtime
verification remain necessary before treating any output as evidence.
