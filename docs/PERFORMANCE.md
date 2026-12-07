# Performance probes

## Durable BenchmarkDotNet harness (#156/#158/#160)

See [the benchmark program documentation](../benchmarks/System.Text.Xml.Benchmarks/README.md#benchmarkdotnet-comparable-public-serializer-operations-p4)
for `--bdn` and `--bdn-verify`. The warm owned byte-array/span and synchronous borrowed
stream matrices use genuine native BCL reads and writes plus reflection, generated Default
and generated Metadata. The separate eight async API cases use completed in-memory I/O
and no fabricated native async peer. Four additional async cases guarantee one incomplete
synthetic memory-transport await, including release scheduling and full public completion;
these are not physical I/O or backpressure measurements. The separate 35 namespace-aware token cases
compare native/public complete stream reads and owned writes, plus public span/sequence
push reads, through 4,320,037- and 10,800,037-byte documents. The token owned-write
category includes the public async Stream adapter with a 4096-byte stage, completed
MemoryStream transport, explicit completion/flush and owned byte-array output;
its genuine native peer is synchronous. A separate two-case synthetic suspended
async token write pair compares genuine native async XmlWriter and public async
Utf8XmlStreamWriter on the same reused memory sink, observing one incomplete
nonempty transfer and full settlement, with owned result copy. Scheduler/controller
costs are included; two corresponding synthetic suspended async read cases use
complete ordered event arrays with independent event/EOF/ownership checks on a
reused read-only input. No physical transport/backpressure claim. The 18 dictionary object cases compare reflection and actual generated metadata
routes separately, with no native `XmlSerializer` peer for dictionary members. The separate
24 string API cases match complete owned string operations against genuine native peers,
without timed UTF-8 transcoding or byte-handler claims. Six library-only nullable
attribute owned writes distinguish direct generated output from metadata without a
fabricated native peer. The nested owned-byte/span size ladder includes 256- and
32,768-item graphs (19,814 and 2,632,314 UTF-8 bytes), with genuine native peers
and full value/byte oracles. Eight comparable flat integral-width cases add signed/unsigned
extreme values in attributes and elements, with identical native and owned literals. Eight positive
init-only/required-present cases compare the same all-present native document, not required-policy parity.
Three additional synthetic deferred transfer/flush writes and one staged two-deferred-input scalar read
remain library-only async cases. Four synchronous scalar-root cases compare the
same independent 28-byte escaped string document with native XmlSerializer and
public built-in scalar dispatch (no generated scalar distinction). Six case-insensitive nested reads
use the matching exact Nested3/Nested256 fixtures plus alias correctness checks; compare the enabled
option's reflection/Default/Metadata routes with existing case-sensitive controls. Across 361 cases, 57 fixture/carrier preflights check literal-byte/string, typed-value
and/or ordered expanded-name event oracles for the applicable operations, record loaded Core
and fixture hashes, and export raw BenchmarkDotNet results with allocated bytes/op.
CI gates preflight correctness, not timing. Warm jobs also export actual per-case
[document/byte throughput and optional compiler/runtime capture](../benchmarks/System.Text.Xml.Benchmarks/README.md#compiler-and-runtime-capture-156).
On the exact throughput-reporting source `1e16d490eaa6208881ecc2387c6d408f8fd56591`
(integrated as `da678c03d048e1ab32e43b844111ea8ffff9571a`, same tree), the capture
recipe was independently checked over nine actual parent/child compilations,
1,887 precompile input occurrences and 212 matching portable-PDB document hashes
(including 18 generator outputs). Nine late SDK globalconfig and nine SourceLink
occurrences had endpoint-only hashes. Two real warm Flat write cases, SDK10.0.300,
.NET10.0.8, Ryzen 5900X CPU2 with explicit observed child tiering/PGO/QuickJit/ReadyToRun
settings, independently checked the same 69-byte literal, actual child identities,
13 retained Result samples each, and reported rates:

| Route | Mean ns ± error | Documents/s | MiB/s | B/op |
|---|---:|---:|---:|---:|
| Native | 626.253 ± 7.232 | 1,596,800 | 105.075 | 8,296 |
| Generated Default | 804.620 ± 5.325 | 1,242,823 | 81.782 | 1,040 |

Raw private evidence: `/var/tmp/stx-p4-bdn-provenance01-evidence/receipt.md`.
This is a bounded configured-profile observation, not a historical speedup,
cryptographic attestation, per-method JIT proof or controlled regression budget.
The same harness can opt into exact-version
local Core and SourceGeneration packages using the [package-consumer mode](../benchmarks/System.Text.Xml.Benchmarks/README.md#package-consumer-benchmark-mode-158);
actual child package/PE/analyzer provenance is required for package-consumer measurements.
The separate process-fresh Flat and Nested10/256 probes cover selected initialization
plus one first public operation per child, excluding runtime startup; see the
[cold-flat](../benchmarks/System.Text.Xml.Benchmarks/README.md#process-fresh-flat-first-operation-probe-158)
and [cold-nested documentation](../benchmarks/System.Text.Xml.Benchmarks/README.md#process-fresh-nested-first-operation-probe-158).
The separate [incremental token read peak-memory probe](../benchmarks/System.Text.Xml.Benchmarks/TOKENS.md#incremental-token-read-process-peak-memory-157)
uses full event validation without a materialized result array, and direct Linux
child resident high-water observations for both multi-MiB sizes. The current
12-child actual measurements are reported in the [final local campaign](PERFORMANCE-P4-FINAL.md#incremental-process-lifetime-rss-157),
not managed heap peaks or controlled release budgets.
A separate bounded [Nested32768 post-full-GC observation](../benchmarks/System.Text.Xml.Benchmarks/README.md#managed-retention-observations-158)
checks sampled weak identities, not whole-graph retention or peak memory. Broader cold, incremental/raw and peak-memory
coverage, real transport/backpressure, expanded model/profile and repeatable-hardware regression policies remain open; this
harness is not a library-wide performance acceptance or a controlled release baseline.

See the [accepted per-revision P4 measurement snapshot through PR322](PERFORMANCE-P4-PR322.md),
[supplement through PR327](PERFORMANCE-P4-PR327.md), [supplement through PR338](PERFORMANCE-P4-PR338.md),
and [supplement through PR344](PERFORMANCE-P4-PR344.md) for individual matched results, raw evidence pointers, native controls, carrier/package
baselines, held experiments, and the remaining controlled regression-gate work.
The [final local measured campaign](PERFORMANCE-P4-FINAL.md) adds the complete
361-case warm numeric summary, current cold/retention and incremental RSS evidence,
private asynchronous allocation/RSS witness, and terminal optimization dispositions.
It is revision-qualified descriptive evidence, not controlled release acceptance.

## Historical equivalent-XML string benchmark correctness foundation (#5)

Historical tool profile: `equivalent-xml-string-api-v1`. Run from the repository root:

```sh
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --verify-only
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 1000
```

This is a local warm **string-API** probe, not a CPU/stack/allocation profile, controlled release
baseline, regression threshold or superiority claim. The JSON report retains108 raw trials and
18 independently calculated timing/allocation median pairs. Six operations rotate across six
rounds (each position once), after1000 warmups per operation. Large cases use N/32, minimum1;
reported actual N must be used. Per-thread allocations exclude other threads. No affinity,
frequency, concurrent-load or tiered-JIT isolation. CLI default20000/positive integer remains;
extra/mixed/malformed/overflow/nonpositive arguments reject. Measurements require Release.

All fixtures must validate BEFORE any warmup/timing: ordinal-exact reflection/generated writes,
strict Id/ordinal Name/ordered-list roundtrips, and native BCL XML-tree comparison using bounded,
DTD-prohibited readers. Native writer settings match core (including Entitize); native read includes
the same reader wrapper and EOF check, so wrapper costs are measured. Every reader uses the SAME
common wire. This is not identical raw API work, malformed-input parity or UTF8-stream measurement.

**BCL writes are not always byte-identical.** Empty Name yields `<Name />` versus `<Name></Name>`.
For this fixed simple model only, native comparison normalizes the empty-content spelling flag in
privately owned preflight DOMs before standard XNode.DeepEquals. Actual serialized strings/models
are untouched. It is not general XML semantic equality, C14N or a production DOM implementation.
Post-run output byte lengths/hashes/equality flags expose lexical differences, but are endpoint
observations—not attestation of every timed output. Empty-tag normalization adds no timed work.

Executed SDK10.0.300/.NET10.0.8/CachyOS x64/Ryzen9 5900X smoke run (N1000 requested):

| Case | Actual N | Write ns/op reflection / generated / BCL | Read ns/op reflection / generated / BCL | Output UTF8 bytes reflection / generated / BCL |
|---|---:|---|---|---|
| Empty string/list |1000|4013.6 /3863.4 /2901.2|1317.1 /1213.5 /3018.3|50 /50 /45|
| Unicode/escaping/CRLF text |31|36819.4 /38250.0 /33900.0|28054.8 /28135.5 /30083.9|7282 /7282 /7282|
| 256 signed list items |31|116314.5 /115777.4 /80233.9|32971.0 /32537.1 /27711.3|4100 /4100 /4100|

Tiny31-operation batches and uncontrolled conditions make these **smoke observations only**; do
not rank implementations or compare them as regressions against the older unequal-wire probes.
Full allocation medians and raw sample metadata are recorded in the
[evidence summary](evidence/equivalent-benchmark-summary.json); raw local JSON remains ignored.

Three real benchmark verify attempts exited134 before measurement and remain preserved:
(1) negative self-check assumed valid controls, masking an actual mismatch; (2) corrected preflight
revealed empty-tag byte inequality; (3) bare XNode.DeepEquals also distinguished null versus empty
content. Verified .NET10 XContainer source explains that last distinction; explicit comparison-only
normalization fixes it. Final self-check rejects changed Id/order/model fields, exact-wire tampering,
measurement before all preflights, and incorrect median. Final verify and smoke run exit0; six
intentional invalid-CLI probes exit134. All2016 unfiltered tests pass; separate Release build0/0.
See verification checkpoint38. No core/project/dependency/test-source change or #5 completion claim.

## Historical initial baseline (provisional)

Command: dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 100000

Environment: SDK10.0.300, .NET10.0.8, CachyOS Linux x64, AMD Ryzen9 5900X, frequency boost enabled.
Five sequential rounds per operation after 1,000 warmups; median elapsed-time sample shown.
No CPU affinity/frequency isolation or concurrent-load control. GC.GetAllocatedBytesForCurrentThread
excludes allocations on other threads. This is a small reproducible probe, not a release benchmark suite.

Initial cf44593 local run:

| Path | ns/op | B/op |
|---|---:|---:|
| Reflection serialize | 1,319.5 | 15,112.0 |
| Generated serialize | 1,322.5 | 15,112.0 |
| BCL XmlSerializer serialize | 1,501.3 | 15,872.0 |
| Reflection deserialize | 1,869.4 | 11,495.7 |
| Generated deserialize | 1,818.9 | 11,495.7 |
| BCL XmlSerializer deserialize | 3,507.3 | 13,824.0 |

Cold reflection serialization observed 11.626ms (includes JIT); generated 0.463ms ran AFTER it and
was partially pre-JITed. Those cold values are NOT comparable source-generation speedup evidence.
A shorter 10k-iteration run had substantially different timings due to warmup/tiering/noise.
Wire shapes and output declarations/namespaces differ from the BCL serializer. Do not generalize
these numbers to arbitrary models, XML processors, STJ JSON, machines or runtime versions.

## Checkpoint2 reader-guard probe

Same command/environment, no controlled before/after experiment:
reflection/generated serialize **1337.0 / 1280.2ns**, BCL1464.3ns;
reflection/generated deserialize **1946.4 / 1827.6ns**, BCL3329.3ns.
Allocations remained **15112B/op write**, **11495.7B/op read** for both library paths;
BCL15872B /13824B. Valid element guard checks do not materialize a document or per-node buffers.
These noisy samples do not establish a speedup or prove absence of a regression.

## Optimizations present

- Per-options ConcurrentDictionary<Type, Lazy<XmlTypeInfo>> caches exactly-once contract construction.
- Static GetOrAdd factory plus explicit state avoids allocating an instance factory delegate on cache hits.
- Frozen options and immutable metadata; operation-local cycle and seen-member state.
- Expanded-name member maps; no repeated linear property search during reads.
- Collection-shape cache; reflection discovery not repeated per collection.
- Generated typed getters/setters/constructors, with thread-safe Lazy metadata publication.
- Direct XmlReader/XmlWriter stream traversal; no intermediate DOM for serializer operations.

## Still needed

Actual CPU/allocation profiles across realistic payloads; single-value/object/list/small/large/Unicode matrices;
fair equivalent-wire-shape comparison; process-isolated cold starts; regression CI with controlled hardware;
generated direct writer handlers; scalar span formatting; pooled buffers; segmented UTF-8 read/write;
reflection-free collection metadata; NativeAOT publish/run. These remain open in issues #5/#6.
