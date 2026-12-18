# BenchmarkDotNet: comparable public serializer operations (P4)

> **Current SDK & Targets (`main`):** Built with repository SDK `11.0.101` (`global.json`). The default target is `net10.0` (BenchmarkDotNet `0.15.8`); set `EnableNet11Benchmarks=true` for `net11.0` (`BenchmarkDotNet` `0.16.0-preview.2`, `runtime-async=on` unless `UseRuntimeAsync=false`). See [../../docs/PERFORMANCE.md](../../docs/PERFORMANCE.md) for current `P22`/`P25`/`P29` measurements alongside the historical `P4` campaign.

The default `net10.0` target uses BenchmarkDotNet 0.15.8 with `MemoryDiagnoser` and full JSON
exports. It compares warm public reflection, generated Default and generated
Metadata byte-array/span operations to a cached **genuine** `System.Xml.Serialization.XmlSerializer`.
The native read uses its own decoder/reader; it does not use the compatibility bridge.
The complete native write includes stream/writer construction, close and returned array copy.

The comparable owned-byte/span matrix is 216 cases: flat scalar (69 bytes), flat attributed (65 bytes),
nested three-item (494 bytes), nested ten-item (908 bytes), medium nested 256-item
(19,814 bytes) and large nested 32,768-item (2,632,314 bytes), nullable scalar
values (65 bytes) and nulls (185 owned bytes, 181 native bytes), and long Plain,
Escaped and Unicode text (10,042, 27,542 and 17,542 UTF-8 bytes respectively).
Each long-text payload contains 10,000 UTF-16 code units. Text-content-only and
numeric-attributed text fixtures contain 80 or 500 UTF-16 code units (219/1227
and 260/1268 UTF-8 bytes respectively). Ordinary default-namespace elements
and mixed inherited/changed/reset namespaces with a numeric attribute add two
fixtures (90 and 146 UTF-8 bytes, identical owned and native literals). Numeric element-only
flat contracts add compact and two-space/LF indented fixtures (116 and 129 UTF-8 bytes).
Optional null omission adds all-null/mixed/present and attributed present/null fixtures
(16/75/161 and 96/33 UTF-8 bytes). Native uses its standard `ShouldSerialize` convention
for equivalent omission; the owned library uses local `WhenWritingNull` member conditions.
Wide numeric Int64/Decimal attribute/element and nullable cases add two fixtures
(228 bytes present, 331 owned/327 native bytes for nil), including independent decimal scale checks.
Additional integral widths add one ordinary flat fixture with sbyte/byte/short/ushort elements
and uint/ulong attributes at signed/unsigned extremes, identical native and library literal wires.
The two larger `Order` graphs retain the same root, array and address fields as the small
fixtures, with unique item numbers, exactly representable half-integer prices and escaped
ampersand/Unicode codes. Their full literal UTF-8 hashes are independently pinned; both
native and library routes use identical bytes and verify every item. These add only owned
byte/span cases (no new borrowed or string cases), not peak-heap measurements.
Each comparable fixture has four read and four complete byte-array write operations. Every setup validates independently authored literal UTF-8
and every expected typed value for all four routes before timing. Native null output
uses `p2:nil` rather than `xsi:nil`; both exact literals are checked separately.
Null-write comparisons therefore use equivalent XML, not identical output bytes. Generated Default
and Metadata are distinct; the preflight logs the observed Default direct-write
handler availability, not a claim that a direct read or all generated operations
are fast paths. Generated source review and current dispatch tests remain authoritative.

The separate synchronous borrowed-stream matrix adds 24 cases (Flat, Nested3, Nested10;
eight routes each). Caller-owned input/output `MemoryStream`s are allocated once in setup,
then reset inside every timed invocation. Writes include completion of the public
serialization operation and return length, not an owned array copy. Native creates and
disposes a genuine `XmlWriter`; reads create/dispose a genuine `XmlReader` and check document
completion. Both implementations leave the caller stream open. Setup exercises the same
operation bodies twice per route, verifies independent literal bytes and typed values,
stream position/length, open ownership, input bytes unchanged and stale-output truncation.
The separate async API matrix adds eight cases: three flat writes (69 bytes), three
long escaped-text object writes (27,542 bytes), and two built-in scalar string reads
(28 and 22,017 UTF-8 bytes). Writes compare reflection with actual generated Default
and Metadata context options; these are metadata-driven async writers, not direct
handler measurements. Scalar reads have no distinct generated binder. All await the
public async operation to completion using caller-owned MemoryStreams, reset inside
the timed invocation. Setup repeats each body twice, checks literal bytes or typed
values, document completion/stream ownership and input preservation or output
truncation. This intentionally measures completed in-memory I/O, not suspended-await
scheduling or physical I/O throughput; the wrapper's returned Task is included.
There is no native XmlSerializer async peer, so these rows are **not comparable** to
native async; reflection is the write baseline within this separate family.
The separate single-suspension synthetic-memory family adds four cases: three Flat
writes (69 bytes) and one built-in scalar read (28 bytes). Each invocation resets a
borrowed memory stream, retains the actual memory for its first nonempty async transfer,
requires the public operation to return incomplete, then queues release and awaits full
completion. Remaining transfers and flush complete in memory. Setup repeats each timed
body twice and checks one gate/release per call, exact bytes/values, no retained memory,
completed flush/read EOF, position/length, input preservation and open ownership. This
measures end-to-end synthetic suspended-memory invocation including gate allocation,
thread-pool release and continuations, not isolated serializer overhead or physical I/O.
No native async peer; reflection is the write baseline. BDN managed B/op includes the
harness operation's reported allocations, not exact cross-thread or peak-memory attribution.
The separate three Flat write routes with a deferred flush reuse the same first
nonempty transfer gate, and independently defer the one public `FlushAsync`
request until its gate has been observed. The controller observes the public
operation incomplete with the transfer pending before queuing its release, then
observes it incomplete with the flush pending after the transfer has settled
before queuing the second release. Setup repeats each route twice and checks
both gate settlements, exact literal bytes, position/length, truncation and
borrowed ownership. This measures two staged deferred memory operations including
harness scheduling and continuations, not proof of two particular state-machine
await registrations, physical I/O or backpressure. Actual generated writes are
metadata-driven; no native async peer, reflection is the comparison baseline.
A separate scalar read case uses the same 28-byte positive String document and
independently deferred nonempty memory reads twice. The first queued release
returns at most four bytes; the second gate is observed while the public operation
is still incomplete after the first transfer settled. Both releases and the full
operation are awaited. Remaining reads complete in memory to EOF. Setup repeats
the operation twice, checks both positive transfers/cleared memory, exact value,
input identity/position/length and borrowed-open ownership. The timed invocation
includes synthetic gate and readiness coordination; it does not measure exact
await-registration counts, physical I/O, real backpressure or cancellation. Scalar
reads have no separate generated binder or native async peer.
The separate namespace-aware token matrix includes 35 cases / five preflights
([token matrix details](TOKENS.md#benchmarkdotnet-namespace-aware-token-matrix-157)).
It measures complete token operations, not an object binder: owned UTF-8 writes,
stream reads against genuine native `XmlReader`, and span/segmented sequence push
reads (no native push equivalent), through 4,320,037- and 10,800,037-byte documents.
The public async Stream writer uses a 4096-byte stage and completed MemoryStream
transport, explicit completion/flush and an owned result copy. Its native write
peer is synchronous, not native async or suspended transport. These operations
return whole owned arrays, not bounded-retention streaming. Two additional token
write cases at 160 items use genuine native async XmlWriter and public async
Utf8XmlStreamWriter on the same reusable, preallocated synthetic memory sink.
The first nonempty write returns incomplete; the controller observes it, releases
it once and awaits full completion/flush/disposal as applicable before copying
owned bytes. Scheduling, sink reset and output copy are timed; setup requires
exact output, repeated settlement and ownership. Two corresponding synthetic
async read cases use the same 160-item read-only memory input and first incomplete
read/release controller, yielding all 963 ordered events through EOF. Native async
value retrieval and ordinary reader disposal, public completion counters, input
preservation and borrowed ownership are verified. No physical I/O or real
backpressure claim. The separate dictionary object matrix adds 18 library-only cases: 4, 256 and 4096
`Dictionary<string, int>` entries (256, 14,561 and 236,948 UTF-8 bytes). Keys contain
escaped ampersands and Unicode; signed integer values and every key/value are checked
against a deterministic fixture, including independently pinned literal wire hashes.
All six complete owned byte-array write/span read routes use public APIs with warmed
reflection or actual generated Default/Metadata contexts. Both generated modes use
metadata for this collection-bearing contract. BCL `XmlSerializer` does not support
`IDictionary` members, so no native result or ratio is fabricated; reflection is the
baseline within each read/write category. These are ordinary object graphs, not raw
token or concurrent dictionary measurements. The separate string API matrix adds 24 cases
(Flat, Nested3, Nested10, 68/494/908 UTF-16 code units, or 69/494/908 UTF-8 bytes for
fixture identity only). It compares complete public `Serialize`/`Deserialize(string)`
operations with cached genuine native XmlSerializer using a new StringWriter/XmlWriter or
StringReader/XmlReader per invocation. Native writes include writer completion and returned
string; native reads verify document completion. Public generated string operations use
actual Default/Metadata context options and the metadata binder, not byte-only direct
handlers. Setup repeats all eight operations, checks exact literal strings and complete
model values, and logs the independently pinned UTF-8 fixture identity. No UTF-8 transcode
is timed; report string latency and managed B/op separately from byte/stream throughput.
The six library-only nullable attribute cases measure complete owned writes with
both optional `int?`/`bool?` attributes present or absent and one integer element.
Setup checks literal bytes, round-trip values and actual Core capability/handler
selection; an earlier Core keeps generated Default metadata-only. Native nullable
value attributes have no ordinary equivalent, so no native comparison is made.
The eight InitRequired cases compare complete positive owned-byte writes/span reads
of a mixed init-only and settable scalar model with `[XmlRequired]` on its init-only
integer. All members are present; exact literal bytes and values must match all four
routes. The native comparison is for that ordinary document only: it does not
establish native enforcement of the library's `XmlRequired` policy or equivalent
construction/callback ordering. This is not C# `required` keyword coverage. Setup
records actual generated writer availability; generated reads use metadata.
Four scalar-root cases compare complete owned UTF-8 writes and reads of the
same non-null escaped Unicode string (`<String>`, 28 bytes) with cached genuine
native XmlSerializer and public built-in scalar dispatch. Native uses explicit
matching root/namespace settings and complete reader/writer disposal; setup
requires independent literal bytes, exact scalar values, input preservation and
native EOF/ownership. No separate generated scalar handler row. These new cases
are source-ready for the final measurement campaign.
Six case-insensitive nested read cases use the same exact Nested3/Nested256
fixtures and complete value oracles with reflection, generated Default and Metadata.
Setup also checks member aliases under the enabled option. Compare against the
existing matching case-sensitive read rows; no native option-equivalence claim.
The total is 361 cases / 57 fixture-carrier preflights; setup correctness is not
per-invocation validation during measurement. A separate incremental token read
[peak process memory probe](TOKENS.md#incremental-token-read-process-peak-memory-157)
uses the two multi-MiB fixtures, four in-memory correctness routes and 12 fresh
file-read children for actual Linux process-lifetime RSS high-water observations.
It is not an additional BDN case or managed heap peak/retention measurement. The
12 actual observations and the full361 warm campaign are summarized in the
[performance documentation](../../docs/PERFORMANCE.md) and [P4 final 361-case warm CSV](../../docs/evidence/p4-final-warm-summary.csv).
Compare only like carriers.

```sh
dotnet restore System.Text.Xml.slnx
dotnet build System.Text.Xml.slnx -c Release --no-restore
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --bdn-verify
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --bdn --filter '*FlatBench*' --job Dry --noOverwrite --keepFiles
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --bdn --filter '*' --noOverwrite --keepFiles
```

## SIMD kernel microbenchmarks (`--simd-verify` / `--simd-bdn`, P25.10 / P29.10)

`SimdKernelMicrobenchmarks` (`SimdKernelMicrobenchmarks.cs`, source-mode only — excluded when `STX_PACKAGE_BENCH` is defined) compares the library's SIMD kernels (`XmlBase64Whitespace`, `XmlCharacterScan`, `XmlByteScan`, `XmlAsciiWrite`, `XmlEscapeScan`, `XmlUtf8Transcoder`, `XmlBufferedScan`, `XmlSingleByteDecoder`, `XmlPreflightSimd`, `XmlEncoding.CountUtf16Chars`, `XmlName`, and `XmlWhitespace`) against scalar controls and `.NET` BCL equivalents (`SearchValues`, `MemoryExtensions.CountAny`, `Utf8.FromUtf16`, `Encoding.UTF8.GetCharCount`, `Encoding.GetChars`).

`SimdWidthConfig` runs `ShortRun` jobs across width tiers: `Scalar` (`DOTNET_EnableHWIntrinsic=0`), `Vector128` (`DOTNET_EnableAVX2=0`, `DOTNET_EnableAVX512F=0`), `Vector256` (added when `Avx512F.IsSupported` with `DOTNET_EnableAVX512F=0`), and `HostDefault` (AVX2 on this x64 host; AVX-512 / ARM64 AdvSimd remain unmeasured on physical hardware). Override default lengths (`8,24,64,256,4096,16384`) via `STX_SIMD_BENCH_LENGTHS` (e.g., `STX_SIMD_BENCH_LENGTHS=64,4096`).

```sh
dotnet build benchmarks/System.Text.Xml.Benchmarks -c Release
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --simd-verify
STX_SIMD_BENCH_LENGTHS=64,4096 dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- \
  --simd-bdn --filter '*Base64_RemoveSpacing*' '*Encoding_CountUtf16Chars*' --noOverwrite
```

Separately, `--node-edit-verify` and `--node-edit-bdn` exercise `EditableNodeBench` (`System.Text.Xml.Nodes`).

---

Use `--filter` to select specific operations or shapes (for the main `--bdn` suite). Keep `--job Dry` for
readiness only; default out-of-process warm jobs provide measured results, and
native is the baseline within comparable synchronous native/library categories
and the token owned-output category (including the completed-memory public async
Stream adapter) and separate synthetic suspended async token write/read pairs;
span is the token push baseline and reflection is the dictionary baseline.
`--bdn-verify` checks fixture and carrier correctness in both configurations. It skips timing. The timing mode requires Release. Preserve
full raw JSON, CSV/Markdown and logs, build and generated-source identity (emitted
sources under `obj/generated/<Configuration>`), SDK/runtime, fixture and loaded Core
SHA-256, configuration and machine/affinity. BenchmarkDotNet rebuilds child projects;
retain them with `--keepFiles` and use the child preflight's actual Core hash rather
than assuming the outer build's binary was loaded. Compare revisions
using the same harness source, matching Core and generator produced together, same
runtime/fixtures and equivalent output lifecycle; run sequentially on repeatable quiet
hardware. Treat out-of-process warm timing and allocated B/op separately; compare
confidence intervals and native-control drift, not selected best samples. Do not infer
CPU counters, peak heap or general serializer superiority from these rows.

For successful warm throughput jobs, the parent also writes a uniquely named
`stx-throughput-*.json` beside the BDN reports. Each row identifies its BDN case,
job, log, mean in nanoseconds and its actual child preflight, with document/s
(`1e9 / mean`) and MiB/s (`document/s * bytes / 1048576`). Native owned writes
use `nativeBytes`; native reads use the same input bytes as library reads. String
rows report UTF-16 code units and document/s only: the UTF-8 fixture identity is
not measured transcoding. Each current operation processes one document; a missing,
ambiguous or inconsistent child preflight, unsupported fixture, non-single-document
operation or invalid mean leaves `Rate` null rather than borrowing another child's
size. Dry/ColdStart and Monitoring do not emit warm throughput rows. This report
uses BDN's retained Result mean (not the unfiltered Actual population), not a
separate timer or physical I/O rate. The parent assembly informational version and
file hash identify the observed parent; the preflight identifies the observed child
Core file. They do not attest a clean checkout or source-to-binary provenance.
Retain the exact commit/working patch and generated child artifacts separately.

### Running on .NET 11

The default target is still `net10.0`. From the repository root, set the MSBuild
property as an environment variable for the entire run so that BenchmarkDotNet
also receives it when it rebuilds the project. The `net11.0` target enables Runtime
Async in both the benchmark and library. The analyzer stays on `net10.0`.

```bash
(
  set -eu
  unset STX_BENCHMARK_PACKAGE_VERSION
  export EnableNet11Benchmarks=true
  bench=benchmarks/System.Text.Xml.Benchmarks
  out=$(mktemp -d)
  echo "$out"
  dotnet build "$bench" -c Release
  host="$bench/bin/Release/net11.0/System.Text.Xml.Benchmarks.dll"
  dotnet "$host" --bdn-verify
  dotnet "$host" --bdn --filter 'P4Performance.FlatBench.GeneratedDefaultWrite' \
    --job Dry --keepFiles --noOverwrite --artifacts "$out/smoke"
  dotnet "$host" --bdn --filter '*' --keepFiles --noOverwrite --artifacts "$out/warm" \
    --warmupCount 24 --iterationCount 24 --iterationTime 250 --outliers DontRemove
  for name in cold-flat cold-nested nested-retention token-peak-memory; do
    python3 -I -B "$bench/run-$name.py" --framework net11.0 --output "$out/$name"
  done
)
```

The whole-document BCL controls [handle the top-level closing tag](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.Xml/src/System/Xml/Serialization/XmlSerializationReader.cs#L1900-L1921)
when deserialization leaves it on the cursor. They still require EOF after
permitted trailing whitespace, comments or processing instructions. This applies
to the benchmark paths that pass an explicit reader. It leaves the framework
serializer's own Stream overload and production reader behavior unchanged.

The scripts require a clean committed checkout. They record the target and check
the actual child runtime as well as the library identity. Generated sources for
this target use `obj/generated-net11.0/Release`, separate from `obj/generated/Release`
for .NET 10. Switching back to the default target requires a fresh restore and
build. Use separate clean worktrees for conventional lowering (`export UseRuntimeAsync=false`)
and Runtime Async. Retain the child build outputs and full log for each.
With `--keepFiles`, 0.16 places generated projects in `$bench/.bdn/`. Git and
the benchmark project exclude those outputs from source inputs. Archive them
alongside the external results before starting another job.

On .NET 11, the [0.15.8 SDK validator](https://github.com/dotnet/BenchmarkDotNet/blob/v0.15.8/src/BenchmarkDotNet/Validators/DotNetSdkValidator.cs)
fails with `GetRuntimeVersion not implemented for NotRecognized` before it launches
a benchmark, even when the fixture checks pass. Only the opt-in target uses
[0.16.0-preview.2](https://www.nuget.org/packages/BenchmarkDotNet/0.16.0-preview.2),
which [recognizes .NET 11](https://github.com/dotnet/BenchmarkDotNet/blob/v0.16.0-preview.2/src/BenchmarkDotNet/Environments/Runtimes/CoreRuntime.cs).
Keep before and after measurements on the same runtime and BenchmarkDotNet version.
Cross-target results also reflect the different measurement engines.

Check the `// Runtime=` lines for every
child and the loaded core hashes in the fixture preflights. A successful dry run
checks execution only. Report warmup, measured intervals, variation and allocations
with the runtime patch version. Fixed warmup counts do not establish that tiered
compilation has stabilized for every case.

### Compiler and runtime capture (#156)

For a reproducible source-mode record, use a fresh isolated clean worktree at the
chosen commit, fetch/reconcile the authoritative base, and keep a new private
absolute evidence directory outside that worktree. The optional
[`record-compile-inputs.targets`](record-compile-inputs.targets) is not imported by
ordinary builds. With the pinned SDK, explicitly import it in the build environment
so both the parent and BDN's actual rebuilt children record compiler inputs and
outputs. Use the approved NuGet configuration and a sanitized build environment;
MSBuild binlogs can contain evaluated properties, imported files and environment
values. Keep binlogs and private fixture-derived artifacts out of publication.

```bash
# From the clean, fresh source worktree; EVIDENCE is a new absolute directory.
# RestoreConfigFile is the approved absolute NuGet configuration.
(
set -euo pipefail
mkdir "$EVIDENCE"
git rev-parse HEAD HEAD^{tree} origin/main > "$EVIDENCE/source.txt"
git status --porcelain=v1 > "$EVIDENCE/status.txt"
test ! -s "$EVIDENCE/status.txt" || exit 1
dotnet --info > "$EVIDENCE/sdk.txt"
# Source mode; no package-mode or old capture import inherited.
unset STX_BENCHMARK_PACKAGE_VERSION
export RestoreConfigFile
export CustomAfterMicrosoftCommonTargets="$PWD/benchmarks/System.Text.Xml.Benchmarks/record-compile-inputs.targets"
dotnet restore benchmarks/System.Text.Xml.Benchmarks --configfile "$RestoreConfigFile"
dotnet build benchmarks/System.Text.Xml.Benchmarks -c Release --no-restore \
  -p:UseSharedCompilation=false "-bl:$EVIDENCE/parent.binlog" > "$EVIDENCE/build.log" 2>&1
# Linux example: choose and record an available CPU, with the machine otherwise quiet.
taskset -c 2 dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- \
  --bdn --filter 'P4Performance.FlatBench.NativeWrite' 'P4Performance.FlatBench.GeneratedDefaultWrite' \
  --generateBinLog --keepFiles --noOverwrite --artifacts "$EVIDENCE/bdn" \
  --envVars DOTNET_TieredCompilation:1 DOTNET_TieredPGO:1 DOTNET_TC_QuickJit:1 \
    DOTNET_TC_QuickJitForLoops:0 DOTNET_ReadyToRun:1 > "$EVIDENCE/bdn.log" 2>&1
)
```

The subshell stops on a failed command and keeps the import and source-mode
settings local. `--job Dry` may be added when only
checking capture/readiness; it is not a measured baseline. For the warm record,
retain the actual child binlog and generated project/runner, emitted sources,
`stx-project.txt`, `stx-compile-inputs.txt` and `stx-compile-outputs.txt` from
`IntermediateOutputPath` in each actual compilation. Fresh outputs are required:
these files describe what the hook observed, not proof that an incremental
`CoreCompile` ran. Replay the parent and child build `.binlog` with
`dotnet msbuild <path-to-binlog> -v:diag` and reconcile actual Csc commands against
input paths/hashes, intermediate output PEs, generated source/PDB identities and
child payloads. The before/after hook records source, analyzer, reference and
available config/additional/embedded inputs and compiled assembly/generated-source
hashes. SDK inputs added later (notably the default analyzer globalconfig and
SourceLink in the tested SDK) require separate actual-command and endpoint pins;
do not represent those as precompile hashes. Preserve every child before BDN
reuses its output paths. Recheck source state and output identity at the end.

Retain the actual benchmark case/job/launch, child runtimeconfig/deps, BDN runtime
and GC records, explicit launch settings, and child observation of those settings
(e.g. the selected keys from the own child's `/proc/<pid>/environ` on Linux).
Do not collect arbitrary environment secrets. Record actual runtime/library file
identities and affinity, machine/OS and load/frequency context separately. The
explicit settings are configuration evidence, not proof of any individual
method's Tier1 promotion or PGO use. Such a record is finite trusted-build
provenance, not signed or race-proof source-to-binary attestation. Do not infer
controlled-hardware acceptance from CPU affinity or comparing different jobs.

This is a durable subset of #156/#157/#158/#160. Real and multiply suspended async transport, broader raw token profiles,
option/shape extensions, deployment measurements and predeclared
controlled-machine regression budgets remain separate acceptance work; no arbitrary
latency threshold is imposed on ordinary hosted CI. Existing smoke commands below are
unchanged and have different measurement boundaries.

## Managed retention observations (#158)

`--nested-retention-verify` checks all eight positive Nested32768 fixture routes
(2,632,314 UTF-8 bytes), exact wire/full values and initial weak-reference identity
without collecting or measuring heap size. The separate Release-only
`--nested-retention <route>` process prepares only its selected cached backend,
using the same complete owned-byte writes/span reads and genuine native operations
as NestedBench. Each process retains the fixture, input and selected cached backend,
plus preallocated weak handles/counters, across both observations. It validates every
operation, warms five times, takes a baseline after two explicit full blocking GCs
(with finalizer settlement between them), completes twenty further operations,
then takes another post-collection observation. The returned byte array or read root,
first/last item and their Code strings are tracked weakly; no output is intentionally
kept strongly across the collections. Record alive counts for every sampled slot,
not just the root. The weak witnesses are nonexhaustive; zero survivors do not prove
that the whole output graph or every internal allocation was reclaimed.

```sh
# Build from a clean exact source-mode Release checkout first.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --nested-retention-verify
python3 benchmarks/System.Text.Xml.Benchmarks/run-nested-retention.py --output /path/outside/checkout/new-retention-evidence --launches 3
```

The runner launches one process per route and rotates route order each round,
retaining raw JSON, distinct child PIDs, exact fixture identity, loaded assembly
hashes/MVIDs, built binaries and generated sources. Use the same runtime/GC settings
and repeatable hardware for comparisons. Report both observations and their signed
`GC.GetTotalMemory(false)` estimated managed-heap delta, `GetGCMemoryInfo(FullBlocking)`
heap size, fragmentation, committed bytes, collection indices/counts and weak survivor
counts. The approximate heap observations include fixture and harness roots,
validation, selected serializer/context caches and runtime managed state; do not
attribute their difference solely to the serializer or equate committed bytes to
live bytes. Native/Default/Metadata cache construction is outside the baseline
window. This intentionally is not peak heap, process RSS, unmanaged retention,
per-operation allocation, GC pause time, leak detection or elapsed timing. Post-GC
zero or negative deltas are valid observations. CI checks fixture correctness only;
no heap threshold or timing acceptance is implied.

## Package-consumer benchmark mode (#158)

The default harness builds shipping Core and SourceGeneration from project references.
To exercise actual packaged artifacts with the **same** fixtures and timed operations,
set `STX_BENCHMARK_PACKAGE_VERSION` in the process environment to an exact matching
Core and SourceGeneration package version. Only those two shipping references switch
to exact-version PackageReferences; the nonshipping benchmark helper generator remains
source-based. Keep this environment in scope for the complete BenchmarkDotNet process
tree: setting a property only on the initial `dotnet run` does not establish that the
rebuilt child consumed packages.

For local package qualification, use a fresh isolated checkout/output tree and package
cache, with an absolute offline NuGet configuration containing only explicitly staged
local feeds. Include both selected STX packages, BenchmarkDotNet 0.15.8 and its transitive
package closure; pin their archive hashes. For example, from that checkout:

```sh
export STX_BENCHMARK_PACKAGE_VERSION=0.0.0-local
export NUGET_PACKAGES=/absolute/evidence/private-packages
export RestoreConfigFile=/absolute/evidence/NuGet.Config
export NuGetAudit=false
dotnet restore benchmarks/System.Text.Xml.Benchmarks --configfile "$RestoreConfigFile"
dotnet build benchmarks/System.Text.Xml.Benchmarks -c Release --no-restore
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --bdn-verify
dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- --bdn --filter '*FlatBench*' --noOverwrite --keepFiles
```

The local config must clear inherited sources and fallback folders; missing dependencies
should fail offline. Do not reuse source-mode outputs or a cache from another build of a
local version. Inspect actual BDN child restore assets and compiler inputs: no shipping
project references, exact package identities, packaged analyzer used for fresh generated
contexts, and loaded Core PE hash equal to the selected package payload. Retain child
project/assets/generated sources and raw results. A package-mode preflight or result does
not qualify arbitrary package versions, production deployment, or trimming/AOT.

## Process-fresh flat first-operation probe (#158)

Do not use the warm BDN setup or a Dry job as first-call timing: setup calls all
routes, and allocation diagnostics may invoke the workload again. The separate
`--cold-flat <route>` entry measures **one** public operation in a fresh process.
The checked-in runner starts a new process for each of eight read/write routes
(native, reflection, Default, Metadata) on the same 69-byte Flat literal. It
prepares only the literal and sample before timing; new options/context/native
serializer, operation-owned I/O, initialization and the first API call are inside
the interval. It validates the actual retained result after timing, without a
second serialization. `--cold-flat-verify` separately checks all eight routes,
with no timings (also run in both hosted configurations).

```sh
dotnet build benchmarks/System.Text.Xml.Benchmarks -c Release
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --cold-flat-verify
taskset -c 2 python3 benchmarks/System.Text.Xml.Benchmarks/run-cold-flat.py --launches 5 --output /tmp/stx-cold-flat-run
```

Build from a clean committed tree immediately before running. The evidence
folder must be new and outside the checkout. Each sample retains command,
stdout/stderr, exit status, timestamp delta/frequency, calling-thread managed
allocation delta, and loaded XML assembly paths/hashes/MVIDs. The runner pins the
source revision, archives compiled assemblies and generated sources, records SDK and
affinity, rotates route order
and stops on failure. Runtime startup and literal/sample preparation are **not**
measured; neither filesystem caches nor runtime precompilation are disabled.
This is process-fresh initialization plus first-operation latency, not OS-cold
startup, CPU counters, peak heap or total process allocations (calling-thread
allocation excludes JIT/native and other-thread memory). Do not mix with warm
BDN results. Five launches are a bounded observation, not a release regression
budget or general speedup guarantee.

## Process-fresh nested first-operation probe (#158)

The separate `--cold-nested <route> <items>` lane extends first-operation coverage
without changing the flat probe: Nested10 (908 bytes) and Nested256 (19,814 bytes),
all eight native/reflection/Default/Metadata complete owned-byte write/span read
routes per size. It prepares only the model and fixed literal before the timestamp.
Inside the interval, construct the one selected cached backend and call its first
public operation, including the genuine native array-item override construction,
operation-owned I/O and generated/reflection metadata initialization. A native
read does not construct writer settings or namespaces. The retained first result
is checked for exact literal bytes or every typed value after timing; input identity
is checked before and after. No repeat operation is used as the oracle. Generated
nested reads/writes are metadata-driven. `--cold-nested-verify` checks all 16 fixture
routes without timing, in both hosted configurations.

```sh
# Clean exact source-mode Release build first, as for the flat probe.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --cold-nested-verify
taskset -c 2 python3 benchmarks/System.Text.Xml.Benchmarks/run-cold-nested.py --launches 3 --output /tmp/stx-cold-nested-run
```

The runner records each actual child PID, command, raw stdout/stderr, exit, elapsed
timestamp ticks/frequency, calling-thread allocated bytes, fixture hash, assembly
paths/MVIDs/hashes (including loaded CoreLib), exact built/generated sources, dotnet
host hash, SDK/affinity and source revision. Retain compiler invocation evidence
from the exact build when qualifying compiler provenance.
It rotates size/route order and stops on failure. Three launches per size/route
are 48 distinct processes, not warm BDN or post-GC samples. Runtime/process startup
or fixture preparation is excluded; JIT/loader work within the selected first
operation is included. No OS-cold/cache-reset promise, CPU-counter time, peak heap,
whole-process allocation or approved regression threshold. Report raw samples and
variation; do not mix with the flat probe or warm measurements as one controlled ratio.

## Fixed scalar write-cost probes

`--write-cost [--verify-only]` retains the original
`flat-scalar-write-cost-v1` schema and generated-metadata versus handwritten
control semantics. It is not a generated-handler measurement.

`--generated-write-cost [--verify-only]` selects the separate
`flat-scalar-generated-write-cost-v1` profile. It compares
`Serializer.Serialize<WriteCostSample>` with generated metadata against the
actual build-time `GeneratedWriteCostHandler.Serialize(WriteCostSample)` in the
same namespace. That generated symbol is a required integration dependency:
absence must fail compilation, never select a handwritten substitute.

This command admits only the exact sealed fixture and frozen default options,
before constructing models or producing XML. No caller options, configurable
routing for the direct handler, runtime retry, or fallback is provided.
Both paths return a string through StringBuilder/StringWriter, but the public
serializer uses the candidate writer with empty converter registrations and the
direct benchmark handler uses native System.Xml.XmlWriter. The direct path also
avoids general contract dispatch and scalar boxing. This is not a matched-native
backend measurement.

Before any samples, both paths independently execute against literal XML for
minimum/maximum integers, both booleans, empty and null strings (null uses
`xsi:nil`, not empty content), escaping, CR/LF/tab and Unicode. The measured
fixture and both endpoint outputs are also checked. Any mismatch aborts;
verify-only emits no timing samples. These checks are executable gates, not
claims that they have already passed.

## Generated UTF-8 verification (not timing)

`--verify-generated-utf8` accepts no additional arguments. It directly calls the
required build-time `GeneratedWriteCostHandler.WriteUtf8(IBufferWriter<byte>,
WriteCostSample)` and compares against actual generated-metadata
`Serializer.Serialize(Stream, value, frozenOptions)` with both empty converter
registrations (ordinary owned writer) and one unrelated Guid registration
(also owned writer, fail if invoked). Missing generated output
must fail compilation; no handwritten substitute or configurable model API exists.

Independent BOMless UTF-8 literals pin supplementary Unicode, escaping, CR/LF/tab,
integer extrema, both booleans, empty content and null/nil. The null case pins
separate token `/>` and owned ` />` spelling; nothing rewrites either output.
These are executable expectations, **not observed results until execution**.
Real System.Xml reader events (expanding empty-element events only) and generated
metadata deserialization check structure and values. A borrowed sink retains its
prefix and accepts a suffix after return; a bounded sink checks propagated
failure and retained partial bytes. Capture buffers are verifier-owned, not a
handler implementation strategy. Independent emitted-source review must establish
that the handler uses the token writer directly, without fallback or whole-document
buffering; the finite sink checks alone cannot establish allocation behavior.

JSON records exact per-case SHA-256, byte lengths, byte equality, literal checks,
reader/value checks and `verified-byte-equal` versus `semantic-only-between-paths`.
Existing `Native`, `ByteEqual` and `Comparison` field names are retained for
compatibility; the legacy `Native` route now uses the owned writer with unrelated
converter registration, not a native writer peer. `Ordinary` and `OrdinaryByteEqual`
identify the owned writer without that registration. Literal and event checks are
required for both; genuine native comparisons are in the BDN suite.
A mismatch throws before any success report. No timing, performance result,
general serializer parity or execution-readiness claim follows from this route.
After the coordinator-authorized build, run separately and retain stdout, stderr
and exit status (including failures):

```sh
dotnet System.Text.Xml.Benchmarks.dll --verify-generated-utf8
```

## Coordinator-authorized execution only

After generator integration, source review and authorization for the SDK gate,
build Release separately. With the resulting executable assembly:

```sh
dotnet System.Text.Xml.Benchmarks.dll --generated-write-cost --verify-only
dotnet System.Text.Xml.Benchmarks.dll --generated-write-cost
```

Reuse the baseline methodology: run each measurement in a fresh process under
an external hard timeout, retaining separate raw JSON, stderr and exit status
for every attempt, including failures. Do not pool trials across processes or
discard slow samples. Record exact source/build identity, runtime, OS and host
conditions. Replicate processes before interpreting medians.

Each process reuses 1,000 warmups per operation, paired calibration to at least
250 ms for both operations, one frozen iteration count and 16 rounds with
alternating paired order. Raw calibration/trial samples, elapsed ticks,
thread-managed allocations and process-wide collection counts are retained.
Cooperative batch/run limits and their overhead are unchanged; they cannot
interrupt one blocked synchronous call.

This is a bounded warm flat-model probe, not cold-start, general handler
compatibility, configurable options, allocation-stack attribution, CPU-isolated
statistics, backend superiority, AOT safety or issue/milestone acceptance.
No fallback demonstration is included because this benchmark does not authorize
such a feature. Compilation, literal preflight and measured execution remain
separate evidence requirements; source authorship alone proves none of them.
