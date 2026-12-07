# Equivalent UTF-8 token probe (#9 / #155)

## BenchmarkDotNet namespace-aware token matrix (#157)

The separate `P4Performance.NamespaceTokenBench` family in `--bdn` uses the
public `Utf8XmlReader`, `Utf8XmlStreamReader` and `Utf8XmlWriter`, and genuine
native `System.Xml.XmlReader`/`XmlWriter` (no serializer or Core bridge). Five
namespace-aware, escaped Unicode fixtures have 2/160/10,000/40,000/100,000 repeated items,
253/17,317/1,080,037/4,320,037/10,800,037 UTF-8 bytes, and
15/963/60,003/240,003/600,003 ordered events. Root binding,
qualified element/attribute names, namespace declaration, text/reference values,
empty full ends and expanded namespaces are checked against independent literals.
All six operations per fixture materialize equivalent owned `byte[]` or complete
ordered `Token[]`; preflight verifies exact bytes/events and input preservation.
Event hashes encode four NUL-separated UTF-8 fields (kind, name, value, URI)
per event; XML cannot contain NUL. Setup verifies fixed wire and event SHA-256
pins derived independently from the literal/event oracle (not measured output).
The two multi-MiB fixtures retain 3,920,075/9,800,075 UTF-16 event-output units
and 139,357/348,389 caller-owned segments, within the existing byte/event/output
limits; no increased quota or alternate scanning path.

- Write: native MemoryStream and public IBufferWriter-backed output, construction,
  completion/disposal and returned array copy included; identical literal bytes.
- ReadStream: both construct an operation-local MemoryStream over the same input,
  native reader projects complete tokens, public reader collects all batches with
  its 4096-byte buffer; each checks successful EOF and borrowed reader ownership
  before disposing the stream it owns. Both return a complete event array.
- ReadPush: public span and caller-owned stable 31-byte `ReadOnlySequence` segments,
  one final feed with all bytes consumed. Segment chain construction is outside
  timing; native has no direct push equivalent (do not treat stream as an identical
  carrier). Span is the push baseline, native is the stream/write baseline.

```sh
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --bdn --filter 'P4Performance.NamespaceTokenBench.*' --job Dry --noOverwrite --keepFiles
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --bdn --filter 'P4Performance.NamespaceTokenBench.*' --noOverwrite --keepFiles
```

BDN `MemoryDiagnoser` and full JSON record warmed elapsed means/variation and
allocated B/op, not peak heap; the throughput companion uses actual document bytes.
All 30 cases return whole owned results, including the multi-MiB size ladder, not
bounded-memory streaming. No physical I/O, async/backpressure, stream-writer
adapter, isolated ASCII or peak-memory claim. Byte vs character quota machinery is not identical; fixtures stay within
both admitted profiles. The calibrated legacy probe below is unchanged, a distinct
namespace-free workload and not directly comparable to these timings.


Source-only addition; not executed or approved as a performance gate.
After the coordinator's separate Release build, invoke the built application directly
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
