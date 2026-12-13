# How to reproduce the measurements

## Read or verify the archived measurements

Start in the repository root on the evidence revision. The following checks use
Python 3.11 or later. They read the retained samples and compare every table
with a fresh calculation. The patch and integration checks need the full Git history of the
integration branch, including the integrated PR tips, both SOAP follow-ups, Task awaits, streaming numeric reads, the elapsed-warmup driver and the XCPD sample name correction.
The performance section check
uses the README at this revision. Later edits to the README can change that check.

```bash
set -euo pipefail
proof=$PWD/docs/evidence/milestones
python3 -I -B "$proof/micro/verify.py"
python3 -I -B "$proof/micro/secondary.py" verify
python3 -I -B "$proof/pipelines/verify.py"
python3 -I -B "$proof/attributes/verify.py" --project "$PWD"
python3 -I -B "$proof/attributes/checks.py"
python3 -I -B "$proof/attributes/probes/verify.py"
python3 -I -B "$proof/corrected/verify.py"
python3 -I -B "$proof/numbers/verify.py" --project "$PWD"
python3 -I -B "$proof/numbers/checks.py"
python3 -I -B "$proof/numbers/probes.py"
python3 -I -B "$proof/numbers/selection.py"
python3 -I -B "$proof/await/audit.py"
python3 -I -B "$proof/await/gates.py"
python3 -I -B "$proof/await/compare.py"
python3 -I -B "$proof/await/http.py"
python3 -I -B "$proof/await/extended.py"
python3 -I -B "$proof/await/code.py"
python3 -I -B "$proof/await/coverage/verify.py"
python3 -I -B "$proof/stream/gates.py"
python3 -I -B "$proof/stream/http.py" --project "$PWD"
python3 -I -B "$proof/stream/probe.py"
python3 -I -B "$proof/stream/iti38/verify.py"
python3 -I -B "$proof/stream/iti38/verify-events.py"
python3 -I -B "$proof/warmup/verify.py"
python3 -I -B "$proof/warmup/soap/verify.py"
python3 -I -B "$proof/stream/serializer.py"
python3 -I -B "$proof/balanced/verify.py"
python3 -I -B "$proof/balanced/verify.py" --stream
python3 -I -B "$proof/directory-read/study.py"
python3 -I -B "$proof/swap/verify.py"
python3 -I -B "$proof/swap/summary.py"
python3 -I -B "$proof/tiers/verify.py"
python3 -I -B "$proof/tiers/task.py"
python3 -I -B "$proof/tiers/fixed.py"
python3 -I -B "$proof/special/json_check.py"
python3 -I -B "$proof/special/supplement.py"
python3 -I -B "$proof/special/encodings.py"
python3 -I -B "$proof/special/health.py"
python3 -I -B "$proof/special/health.py" --current
python3 -I -B "$proof/special/direct/verify.py"
python3 -I -B "$proof/special/deferred.py"
python3 -I -B "$proof/special/name/verify.py"
python3 -I -B "$proof/special/report.py"
python3 -I -B "$proof/micro/summary.py"
python3 -I -B "$proof/render.py"
python3 -I -B "$proof/verification/metadata.py"
python3 -I -B "$proof/verification/changes.py"
```

The microbenchmark records keep the workload warmups, actual measurements,
overhead-adjusted results, operation and GC counts, preflight digests and binary
identities. See [runs.csv](micro/runs.csv). Fresh-process data include the
assembly and output digests. Fixed-count and calibrated probes retain each batch.
The end-to-end [trial CSV](pipelines/trials.csv) retains the metrics from each run.
The [receipt bundle](pipelines/receipts.json) binds the CSVs to specific hosts,
validation runs, serializer and integration binaries. [Loader events](pipelines/loaded.csv)
come from separate untimed processes. The raw EventPipe files, binary trees and
full logs are local evidence. This directory contains portable summaries and
digests, including trace identities. Digest checks verify the
identified inputs. They cannot establish host conditions or the accuracy of every observation.

## Compare workloads offline

From the repository root, run the following command with an unused output
path. The resulting page contains all data locally and makes no network
requests. Choose a revision pair, runtime and serializer. Filter for SOAP
or MVC, sort by bytes saved or lost and expand a row for sizes, latency,
collections and ranges. Within a row, enter an assumed request rate to
estimate managed allocation traffic. The estimate multiplies the observed
B/request by the entered rate. It does not predict sustainable throughput,
GC pauses or resident memory. The adapter comparisons cover 28 workloads. The
other comparisons cover all 38. Use the HTTP warmup group to compare defaults with a two-second minimum on the updated inputs. The page recomputes the summary for the
visible rows.

```bash
python3 -I -B docs/evidence/milestones/explore/build.py /tmp/xml-pipelines.html
```

To check the controls in a browser, run
`python3 -I -B docs/evidence/milestones/explore/exercise.py /tmp/xml-pipelines.html /tmp/xml-pipelines-check.html`.
Open the second page and check the status line. Both scripts require a
fresh output path.

## Revisions, SDK and host

The reference machine used CachyOS Linux x64, AMD Ryzen 9 5900X, 12 cores and 24 logical
processors, the performance governor and SDK 11.0.101. The two runtime pairs
were Microsoft.NETCore.App and Microsoft.AspNetCore.App 10.0.8 and 11.0.1.
The older runtime is retained for comparison with the published measurements.
Deploy on a supported, patched runtime. See [#652](https://github.com/ChaseDRedmon/System.Text.Xml/issues/652)
for the separate dependency audit and the difference between framework and
package servicing.

| Label | Product input | Benchmark input |
| --- | --- | --- |
| P4 / P9 | `0fb3f61` / `3813ef9` | Previously published .NET 10 runs |
| Prior | `f41d716` | Before #584. Integration driver from `f11b2b4` |
| Pre | `f11b2b4` | Through #587, before the next milestone batch |
| Post | `87a34ba` | Local P7/P12 integration. Tree `93d1f06bb8628384b75532f3dae9df3101fbf0a0` |
| Fixed | [Combined product](micro/product.txt) | P7/P12 pipeline driver from `df6ece1`, the identical post tree |
| Current | [Combined product](micro/product.txt) | Updated pipeline driver and contracts on that same commit |
| Attribute prototype | `0204610` | Both drivers, with the same fixtures as Fixed and Current |
| Corrected attributes | `e3d4525` | Matched SOAP and healthcare runs, direct probes |
| First numeric reader | `5a7ac32` | Balanced numeric selection only |
| Final reader | `455eb8b` | Both drivers, matched runs and direct probes |
| Task awaits | `2d8eb59` | Both drivers and paired 20-case async studies with 24 and 96 warmups |
| Streaming reads | `42e0f4a` | Both drivers, order controls and full serializer sweeps |
| HTTP warmup | `265c075` | Optional elapsed-time minimum and transport diagnostics |
| XCPD names | `13b6090` | Stock reader to library writer, independent gateway and client modes |

The [earlier method](../p7-p12/method.md) and [revision map](../p7-p12/revisions.md)
describe the three fresh pipeline comparisons. The [integration receipt](verification/inputs.csv)
identifies `df6ece1`, the merge of #600 after the first eight PRs. The [overlap list](verification/overlap.csv)
distinguishes the submitted blobs from the applied ones. The Git verifier
recomputes each path-qualified diff, parent chain and tree. The classification
of conflicts and the hashes of edits to transient merge results come from
the original integration run. Git does not retain those transient trees as
merge parents. The [patch reader](verification/README.md#why-a-fresh-clone-may-print-different-patch-hashes)
reproduces the original text index widths independently of Git's local
object abbreviation settings.

For the microbenchmarks .NET 10 uses BenchmarkDotNet 0.15.8. .NET 11 uses
0.16.0-preview.2 with the [benchmark-only changes in #651](https://github.com/ChaseDRedmon/System.Text.Xml/pull/651).
On the prior, pre and post versions this is the same 13-file Git patch. The
changed explicit-reader EOF check affects the native controls listed in
[history.csv](micro/history.csv). #591 removed a benchmark callback, and the
combined run adds the wide-attribute cases. Compare within a runtime. Runtime
and benchmark engine change together across target frameworks.

## Make a fresh run

Use a new directory on the same Linux filesystem with space for builds and
raw traces. The scripts require Bash, Git, GNU coreutils, `taskset`, the SDK and
runtimes above, NuGet packages, ripgrep and `dotnet-trace`. CPU 2 needs a readable
`performance` governor setting. The FHIR bridge, compressed directory and document
transfer drivers use CPUs 2–5 with four reported processors and workstation GC.
The capture checks pin the published host to a Ryzen 9 5900X for the serializer
series and CachyOS for the integration summaries. On a different host, use the
project runners to generate raw reports and analyze them separately. The strict
capture step inside `async-series.sh` also enforces the CPU pin.
Use an isolated machine without concurrent builds or other timed workloads.
The default runners enable tiered compilation, dynamic PGO, quick JIT and
ReadyToRun. They disable quick JIT for loops. They leave system power and GC
policy unchanged.
The dedicated pressure and compression probes below set their own limits.
The original timing builds ran separately from the live NuGet audit. Most portable
scripts use the local SDK and repository audit settings. The paired direct controls
turn off restore auditing for the historical build and the matched comparison.
See the [separate current package checks](verification/README.md).

```bash
set -euo pipefail
repo=$(git rev-parse --show-toplevel)
proof=$repo/docs/evidence/milestones
product=$(head -1 "$proof/micro/product.txt")
box=$(mktemp -d)
cp -R "$proof/runner" "$box/helpers"
mkdir -p "$box/analysis"/{micro/data,pipelines,tiers,special,verification}
cp "$proof/verification/patch.py" "$box/analysis/verification/"
cp "$proof/micro/"{*.py,product.txt} "$box/analysis/micro/"
cp "$proof/pipelines/"*.py "$box/analysis/pipelines/"
cp -R "$proof/tiers/"{*.py,ReadTiers} "$box/analysis/tiers/"
cp "$proof/special/"*.py "$box/analysis/special/"
git -C "$repo" worktree add --detach "$box/milestone-integration" "$product"
cd "$box"
reference=milestone-integration/docs/evidence/p7-p12
test "$(git -C milestone-integration rev-parse 'HEAD^{tree}')" = "$(tail -1 analysis/micro/product.txt)"
```

The scripts write only to new result directories. Keep failed directories for
diagnosis and use new directories for retries. The [runner](runner) copies use
this scratch directory in place of the original host's paths.

### End-to-end runs

Each Release host uses archived source trees. The fixed .NET 11 host retargets
the original integration and contracts projects exactly as in the P7/P12
measurement. The updated .NET 11 host selects the project switch instead.
All hosts run correctness checks before timing. The project output, generated
host copies, target frameworks and async method flags are checked. EventPipe
loader traces run before timings and never contribute timings.

```bash
hosts=(fixed10 fixed11 current10 current11 core11 off11)
for spec in "fixed10 fixed 10 off" "fixed11 fixed 11 both" \
            "current10 current 10 off" "current11 current 11 both" \
            "core11 current 11 core" "off11 current 11 off"; do
  read -r name harness n lowering <<< "$spec"
  bash helpers/pipeline-host.sh "$name" milestone-integration "$product" "$harness" "$n" "$lowering"
done
bash helpers/pipeline-load.sh modules "$product" "${hosts[@]}"
bash helpers/pipeline-timings.sh timings "$product" "${hosts[@]}"
python3 -I -B analysis/pipelines/capture.py timings modules
python3 -I -B analysis/pipelines/verify.py --create --history "$reference"
bash helpers/pipeline-special.sh bridge-compression "$product" current10 current11
```

Each host runs healthcare, MVC and CoreWCF in separate processes. Each suite
runs three times. The updated .NET 11 comparison rotates which compiler mode
runs first. These Kestrel runs use the normal processor set, as in the
earlier runs. Allocation is the difference between process-wide
`GC.GetTotalAllocatedBytes(true)` readings divided by completed requests.
The same process runs client and server. Peak RSS comes from a separate child
for each eligible large case. A zero in the original RSS output means there
was no such child. The FHIR client includes deserialization, with no measurement
of response length, header timing or MiB/s. The other MiB/s values use the sum
of request and response payloads.

We take the median of each metric independently, including each per-run latency
percentile. The [raw trials](pipelines/trials.csv) include counts and elapsed time.
The geometric means weight each workload equally. The comparison checks runtime,
workload, mode, concurrency, number of requests and available request and response
lengths. The historical P9 comparison uses one observation per cell. It is
particularly sensitive to host differences. The updated fixtures are a distinct
series even when a particular payload length stayed the same.

### SOAP attribute follow-up

Run this after the preceding fixed and updated hosts are available. This block
repeats the full pipeline measurement on the [attribute reader change](attributes/README.md).
The [paired verifier](attributes/verify.py) checks both Git trees, the exact two-file
patch, all 54 sessions in each arm and identical benchmark and contract trees.
It checks the byte counts, request counts, model, runtime and concurrency for
every matched pair. The two revisions ran in sequence. Use the native and
reflection controls and the ranges when interpreting small differences.

```bash
followup=02046109f77eaaf30b9e75ef3a0eb7e10e6c42af
git -C "$repo" worktree add --detach "$box/soap-cost" "$followup"
mkdir -p analysis/attributes/probes
cp "$proof/attributes/verify.py" analysis/attributes/
cp -R "$proof/attributes/probes/"{parts,numbers,Trace,verify.py,measure.sh} analysis/attributes/probes/
after=()
for spec in "fixed10 fixed 10 off" "fixed11 fixed 11 both" \
            "current10 current 10 off" "current11 current 11 both" \
            "core11 current 11 core" "off11 current 11 off"; do
  read -r name harness n lowering <<< "$spec"
  after+=("after-$name")
  bash helpers/pipeline-host.sh "after-$name" soap-cost "$followup" "$harness" "$n" "$lowering"
done
bash helpers/pipeline-load.sh new-modules "$followup" "${after[@]}"
bash helpers/pipeline-timings.sh new-timings "$followup" "${after[@]}"
python3 -I -B analysis/attributes/verify.py --project soap-cost --history "$reference" \
  --capture new-timings new-modules --create
bash analysis/attributes/probes/measure.sh controls fixed10 fixed11 after-fixed10 after-fixed11
python3 -I -B analysis/attributes/probes/verify.py --capture \
  controls/parts-base controls/parts-patch controls/numbers-base controls/numbers-patch --create
```

For the direct controls the original fixed hosts supply the serializer,
contracts and fixture builder. Of the product assemblies, only the CoreWCF
adapter switches. The probe source is identical across independent builds.
The balanced tests below also hold the compiled probe binary constant.
Each benchmark process uses workstation GC, one reported processor and
CPU 3. The launcher sets the managed heap limit to 128 MiB. Use the
[study notes](attributes/README.md) for the exact quota settings and
limitations. The direct probes include a deliberately unbounded character
limit for synthetic data only. The full HTTP workloads always use the
application defaults. The separate allocation traces have a wider CPU mask
(2–5) and contribute no timings. The probe program checks the same operations
on traced and untraced paths. It records managed allocations on the executing
thread. The assembly and fixture fingerprints travel with the [retained
observations](attributes/probes/observations.json).

### Corrected attributes, numbers and matched SOAP hosts

The attribute prototype could return a parent attribute on a child after an
invalid scalar. The [corrected host receipts](corrected/receipts.json) include
the failing control and the successful focused and CoreWCF regressions.
The [numeric verifier](numbers/verify.py) checks the follow-up Git trees and
reviewed patches. It reconstructs the complete six-host run on the final
reader. Only the adapter and two test files changed relative to the original
combined revision. The microbenchmarks do not load that adapter.

Use these commands after measuring the original combined product and
attribute prototype. The first numeric implementation is included to reproduce
the choice between the two numeric readers.

```bash
corrected=e3d4525509f0f03287c7c1cbd878ab261905c41c
initial_number=5a7ac320c5a729dfcd35c1ecf6b2a2869857914e
final=455eb8ba0467fb7cbd071b701c91100fd97f3f2e
mkdir -p analysis/{corrected,numbers,swap}
for study in corrected numbers swap; do
  cp "$proof/$study/"*.py "analysis/$study/"
done
git -C "$repo" worktree add --detach "$box/corrected" "$corrected"
git -C "$repo" worktree add --detach "$box/number1" "$initial_number"
git -C "$repo" worktree add --detach "$box/number2" "$final"
latest=()
for spec in "fixed10 fixed 10 off" "fixed11 fixed 11 both" \
            "current10 current 10 off" "current11 current 11 both" \
            "core11 current 11 core" "off11 current 11 off"; do
  read -r name harness n lowering <<< "$spec"
  if [[ $harness == fixed ]]; then
    bash helpers/pipeline-host.sh "corr-$name" corrected "$corrected" "$harness" "$n" "$lowering"
    bash helpers/pipeline-host.sh "initial-$name" number1 "$initial_number" "$harness" "$n" "$lowering"
  fi
  latest+=("final-$name")
  bash helpers/pipeline-host.sh "final-$name" number2 "$final" "$harness" "$n" "$lowering"
done
python3 -I -B analysis/corrected/verify.py --hosts corr-fixed10 corr-fixed11
bash helpers/pipeline-load.sh last-modules "$final" "${latest[@]}"
bash helpers/pipeline-timings.sh last-timings "$final" "${latest[@]}"
python3 -I -B analysis/numbers/verify.py --project number2 --history "$reference" \
  --capture last-timings last-modules --create
bash helpers/swap-hosts.sh matched fixed10 fixed11 corr-fixed10 corr-fixed11 final-fixed10 final-fixed11
python3 -I -B analysis/swap/verify.py --capture matched --create
```

The matched run holds the application, framework files, dependencies and
configuration constant for each runtime. The adapter is the only binary
swapped. A separate loader trace checks each configuration before measurement.
The runner exercises each ordering of the three adapters once, alternates
the runtime that starts first and runs healthcare and CoreWCF separately.
Each of the 72 sessions includes its own application warmup. The six-trial
medians in [changes.csv](swap/changes.csv) compare each metric independently.
The paired changes subtract results with the same repetition number before
taking the median. The native paths and non-SOAP healthcare paths help
estimate run-to-run variation.

```bash
bash analysis/attributes/probes/measure.sh corrected-controls fixed10 fixed11 corr-fixed10 corr-fixed11
bash analysis/attributes/probes/measure.sh final-controls fixed10 fixed11 final-fixed10 final-fixed11
python3 -I -B analysis/numbers/probes.py --capture corrected-controls/parts-patch \
  corrected-controls/numbers-patch final-controls/parts-patch final-controls/numbers-patch --create
cp -R corrected-controls/numbers-patch soap-int-d
bash helpers/order-selection.sh selection corr-fixed10 corr-fixed11 initial-fixed10 initial-fixed11 \
  final-fixed10 final-fixed11
python3 -I -B analysis/numbers/selection.py --capture selection --create
```

These controls retain the measured combined host as the baseline. The
balanced order test uses one compiled probe per runtime. Each process
checks three cases at the default document limit. It runs 512 warmups
and three measured intervals of 1,024 operations per case. We use one
median per process and summarize six repetitions. The archived [selection
records](numbers/selection.json) include every interval, execution order,
input digest and loaded assembly identity. The offline verifier pins the
archived run. A new capture verifies its own manifest and will have
different timings and digests.

### Serializer jobs

Use a separate clean checkout per target. The following commands repeat the
combined product. The main sweep uses one physical affinity mask, 24 warmups,
24 measured iterations, a 250 ms target, no outlier removal and separate
BenchmarkDotNet child processes. The launcher also exercises fresh starts, a
retention probe, peak memory, equivalent API loops and calibrated write and
token probes. The `DefaultJob` run is a separate observation with the engine's
normal iteration policy. The 16 flat cases are always kept. A family with fewer
than 12 retained samples or a sample coefficient of variation over 5% gets a
separate diagnostic repeat. No repeat replaces the first measurement.

```bash
for n in 10 11; do
  work=product$n
  fresh=full$n
  git -C "$repo" worktree add --detach "$box/$work" "$product"
  bash helpers/prepare-target.sh "$fresh" "$work" "$product" "$n"
  bash helpers/micro-target.sh "$fresh" "$work" "$product" "$n"
  mode=off
  proof_args=()
  if [[ $n == 11 ]]; then
    mode=both
    bash helpers/archive-selected.sh "$fresh" saved11 "$work" "$n" "$mode" full 372
    child=saved11/generated/1/b
    proof_args=(--proof saved11/proof)
  else
    app=System.Text.Xml.Benchmarks
    dirs=("$work/benchmarks/$app/bin/Release/net10.0/$app"-Job-*/bin/Release/net10.0)
    test "${#dirs[@]}" = 1
    child=${dirs[0]}
  fi
  python3 -I -B analysis/micro/capture.py "$fresh" "$child" "$reference/post-warm.csv" \
    analysis/micro/data combined "$n" "$mode" full 1 "${proof_args[@]}"
  python3 -I -B analysis/micro/secondary.py capture "$fresh" combined "$n"
  scope=default
  selected=$scope$n
  bash helpers/selected-job.sh "$selected" "$fresh" "$work" "$n" "$mode" "$scope"
  child="$selected/generated/bin/Release/net10.0"
  if [[ $n == 11 ]]; then child="$selected/generated/1/b"; fi
  python3 -I -B analysis/micro/capture.py "$selected" "$child" "$reference/post-warm.csv" \
    analysis/micro/data combined "$n" "$mode" "$scope" 1 --proof "$selected/proof"
done
```

For a repeat run just the block from `scope=default` through the capture
command for the affected target. Set `scope=flat` or `scope=borrowed` so the
job, child directory and proof all use the new output. The retained job directory
moves intact into a new
archive after its binaries, log, engine version and exits have been checked.
.NET 10 and 11 use different generated paths. The earlier .NET 10 jobs use
their original retained children. Their published means and allocation
counts must match the [P7/P12 evidence](../p7-p12/README.md) on replay.

To reconstruct a .NET 11 comparison checkout, apply the benchmark change to
the corresponding product tree. The two checkouts below produce the same trees
as the local `8860aa3` and `875d819` measurements. Local commit IDs can differ.
For pre use `28dd1e277293352a75c9fc398456b04792d9a549` directly.
With the reconstructed checkout already present, start at `prepare-target.sh`.
Use its actual head in place of `$product`, use the stage name `prior`, `pre`
or `post` in place of `combined` and set the full count to 367. Give every
output including the archive and default job a new stage-specific directory.

```bash
python3 -I -B "$proof/verification/patch.py" "$repo" \
  f11b2b47c57c547773fb96b993651ffe81dc36b8 28dd1e277293352a75c9fc398456b04792d9a549 > driver.patch
echo 'b3fb01ecced44a04008076d1f444e32a948bf72d267041c2bffee7d5d29be926  driver.patch' | sha256sum --check
for stage in prior post; do
  if [[ $stage == prior ]]; then
    revision=f41d7166c19e35ef300406a17dccbfe63131ecbe
    tree=c0057388ab8ab47c3fb54b4a57830c71646741d6
  else
    revision=df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf
    tree=df8116992dcf02cad088384f076c62863d06a759
  fi
  git -C "$repo" worktree add --detach "$box/$stage" "$revision"
  git -C "$stage" apply --index "$box/driver.patch"
  test "$(git -C "$stage" write-tree)" = "$tree"
  git -C "$stage" commit -m "Apply benchmark driver for local measurement"
done
```

Fresh timings and local commit IDs are expected to differ. The verifier for the
published dataset requires the original IDs and historical observations. For a
new study keep the generated reports and receipts in their own directory.

A review file search ran briefly on the benchmark host around 16:15 UTC
on December 12 during the .NET 11 pre run. We retained the original eight
`MixedNamespaceBench` rows and repeated the entire family separately using
[measure-mixed.sh](runner/measure-mixed.sh). [Both runs](micro/mixed.csv) are
visible. Time comparisons involving that family and that baseline are blank.

### Runtime async and JIT warmup

The .NET 11 comparison has three compiler settings. `off` selects compiler
state machines. `core` enables runtime async only in System.Text.Xml via a
[project-specific property](runner/core-async.props). `both` uses the selected
projects' ordinary .NET 11 settings including the benchmark application.
We inspect the actual method implementation flags in each job directory.
Project settings alone cannot establish which implementation was executed.

```bash
for m in off core; do
  git -C "$repo" worktree add --detach "$box/product-$m" "$product"
  bash helpers/prepare-async.sh "base-$m" "product-$m" "$product" 11 "$m"
  bash helpers/selected-job.sh "dry-$m" "base-$m" "product-$m" 11 "$m" dry
done
bash helpers/selected-job.sh dry-both full11 product11 11 both dry
bash helpers/async-series.sh series "$product" base-off product-off base-core product-core full11 product11
cp series/data/*.jsonl analysis/micro/data/
python3 -I -B analysis/tiers/trace.py series jit
mkdir analysis/tiers/data
cp jit/*.json analysis/tiers/data/
python3 -I -B analysis/tiers/verify.py --create
```

The [20 async cases](micro/async-pairs.csv) run in all six orders of the three
settings. Each observation includes 24 warmups and 24 measured iterations.
Paired changes compare the same case in the same repetition, then take the
median across the six pairs. The per-mode median ratio can differ from that
paired statistic. We keep the first and last four workload iterations to show
how much the batch timings move. A timing trend alone cannot establish a JIT
transition.

The [separate trace pass](tiers/trace.py) runs four selected workloads per
mode using the binaries and arguments from the first untraced repetition. It
replaces the parent IPC connection with the console host. It checks the
preflight, modules and observed iteration counts. The trace reader correlates
[BenchmarkDotNet engine events](https://github.com/dotnet/BenchmarkDotNet/blob/v0.16.0-preview.2/src/BenchmarkDotNet/Engines/Engine.cs)
with [CLR method load events](https://github.com/microsoft/perfview/blob/v3.1.21/src/TraceEvent/Parsers/ClrTraceEventParser.cs).
It groups by module and method ID within one process. The first interval can
include startup and pilot activity. A new code version does not say how
frequently it ran. Tracing can perturb scheduling. [Trace windows](tiers/events.csv)
are for diagnosis only.

### Follow-up Task awaits

Use the scratch directory from the earlier sections after measuring the numeric
reader. The follow-up is a separate P7 change. Its two comparisons use
the same 20 streaming cases per runtime and all 38 HTTP workloads.
The [receiver inventory](await/audit.csv) comes from Roslyn and the 10.0.8 and
11.0.1 reference packs. Run the standalone source tool outside the checkout.
The same source files can have different sets of target frameworks.

```bash
before_task=455eb8ba0467fb7cbd071b701c91100fd97f3f2e
after_task=2d8eb59cc187990a8738171961dec2440981c214
git -C "$repo" worktree add --detach "$box/task-issue" f11b2b47c57c547773fb96b993651ffe81dc36b8
git -C "$repo" worktree add --detach "$box/task-updated" "$after_task"
mkdir -p analysis/await/data bindings
cp "$proof/await/"{*.py,Lowering.cs,CheckImages.cs} analysis/await/
cp -R "$proof/await/source" task-compiler
packs=$(dirname "$(readlink -f "$(command -v dotnet)")")/packs
dotnet run --project task-compiler -c Release -- task-issue "$packs" >bindings/prior.csv
compiler=task-compiler/bin/Release/net11.0/Classify.dll
dotnet "$compiler" number2 "$packs" >bindings/base.csv
dotnet "$compiler" task-updated "$packs" >bindings/new.csv
python3 -I -B analysis/await/audit.py --project task-updated --capture bindings
```

For the [assembly check](await/lowering.csv), first complete the documented
[regression and separate build](verification/README.md) on both `number2`
and `task-updated` with the shared corpus. Keep the Debug and Release
outputs in the default paths. The PE reader checks method rows, async flags,
compiler state-machine attributes and Task overload references. Its identity
digest covers the method and declaring type rows, names and three async
markers. It does not cover signatures or method bodies. Column counts for
overloads refer to distinct metadata references shared by multiple calls.

```bash
dotnet run --file analysis/await/Lowering.cs -- number2 task-updated >analysis/await/lowering.csv
python3 -I -B analysis/await/audit.py --project task-updated
python3 -I -B helpers/prepare-await.py
for n in 10 11; do
  if [[ $n == 10 ]]; then mode=off; else mode=both; fi
  for arm in bool enum; do
    if [[ $arm == bool ]]; then revision="$before_task"; else revision="$after_task"; fi
    work="await-$arm-$n"
    git -C "$repo" worktree add --detach "$box/$work" "$revision"
    bash helpers/prepare-async.sh "$work-a" "$work" "$revision" "$n" "$mode"
  done
done
bash helpers/await-series.sh task-series 0 8
cp task-series/data/*.jsonl analysis/await/data/
dotnet run --file analysis/await/Lowering.cs -- \
  task-series/10-{bool-1,enum-1,bool-2,enum-2}/generated/bin/Release/net10.0/System.Text.Xml.dll \
  task-series/11-{bool-1,enum-1,bool-2,enum-2}/generated/1/b/System.Text.Xml.dll \
  >analysis/await/children.csv
python3 -I -B analysis/await/compare.py --history "$reference" --create
```

The preparation step copies and adapts the existing job, archiving and
capture scripts in the scratch directory. It checks their exact digests.
The two trials reverse arm order on each runtime. Each trial includes
24 warmup and 24 measured iterations, with a 250 ms target and all
outliers retained. The [child checks](await/children.csv) tie each
measured digest to the expected overload and lowering. Here `bool` identifies the parent and `enum` the updated
Task calls.

Run the .NET 10 diagnostics with the same children and
[iteration markers in BenchmarkDotNet 0.15.8](https://github.com/dotnet/BenchmarkDotNet/blob/v0.15.8/src/BenchmarkDotNet/Engines/EngineEventSource.cs#L23-L26).
The generated runner uses anonymous pipes in this version. Replace the handles
with the console host, preserve the benchmark job and ID and check four
module digests and the benchmark's own verification output. The
[diagnostics](tiers/task.csv) include a second launch for the flat write
and deferred read with [tiered compilation](https://learn.microsoft.com/dotnet/core/runtime-config/compilation#tiered-compilation)
disabled. Event intervals include instrumentation costs. The four cases
are diagnostic examples, with no extrapolation to the other methods.

```bash
python3 -I -B analysis/tiers/trace.py task-series task-jit --task-comparison
mkdir analysis/tiers/task
cp task-jit/*.json analysis/tiers/task/
python3 -I -B analysis/tiers/task.py --create
```

The [additional .NET 10 control](tiers/fixed-pairs.csv) keeps
`DOTNET_TieredCompilation=0` for all 20 workloads. This is a separate
untraced comparison. Each launch uses the corresponding generated program
from the original four .NET 10 jobs, with its own preflight, calibration
and 24 warmup and 24 measured iterations. We preserve the same arm order,
sort the cases within each arm and use the console host. This control
cannot answer how the default tiered runtime performs.

```bash
python3 -I -B analysis/tiers/fixed.py --capture task-series single-tier
mkdir analysis/tiers/fixed
cp single-tier/*.json analysis/tiers/fixed/
python3 -I -B analysis/tiers/fixed.py --create
```

```bash
task_hosts=()
for spec in "fixed10 fixed 10 off" "fixed11 fixed 11 both" \
            "current10 current 10 off" "current11 current 11 both" \
            "core11 current 11 core" "off11 current 11 off"; do
  read -r name harness n lowering <<< "$spec"
  task_hosts+=("task-$name")
  bash helpers/pipeline-host.sh "task-$name" task-updated "$after_task" "$harness" "$n" "$lowering"
done
bash helpers/pipeline-load.sh task-load "$after_task" "${task_hosts[@]}"
bash helpers/pipeline-timings.sh task-http "$after_task" "${task_hosts[@]}"
python3 -I -B analysis/await/http.py --history "$reference" --capture task-http task-load --create
```

The [Task HTTP comparison](await/http/paired.csv) uses matching host and
contract source trees on both sides. The products were compiled separately.
It includes the HTTP client, formatter and serializer changes.
In the [paired summary](await/http/paired-summary.csv), **All MVC** includes
the 10 general and 15 healthcare MVC cases, and **SOAP** includes five
SOAP 1.1 and seven SOAP 1.2 cases. The FHIR HTTP client is the 38th case.
The [historical summary](await/http/summary.csv) groups the healthcare
cases separately and uses **MVC** for the 10 general cases.
Use the [adapter-only runs](swap/README.md) to isolate the earlier SOAP work.

### Optimized serializer listings

Use the completed `task-series` above, the four `await-` checkouts and
their preflight results. We used the [JIT disassembly options](https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/jit/viewing-jit-dumps.md#setting-configuration-variables)
on untimed runs with `DOTNET_TieredCompilation=0`, ReadyToRun enabled,
`DOTNET_JitDisasmDiffable=1` and CPU 2. We pinned the runtime patch and
disabled roll-forward. An initial broad capture printed two methods over
each other during a .NET 10 flush. We retained that capture separately
and excluded it from the comparisons. The [targeted run](runner/await-code.sh)
matches the three changed methods with independent listings in that survey
and the corresponding .NET 10 state machines.

```bash
bash helpers/await-code.sh "$box" "$box/task-series" "$box/task-code"
python3 -I -B analysis/await/code.py --capture "$box/task-code"
```

The script runs `--bdn-verify` using each benchmark host DLL from the
generated child directory. Each loaded serializer must match the recorded
child hash on all 63 preflight lines. We matched all other output against
the separate parent preflight. The [portable check](await/code.py)
reconstructs each original set of files from the [shared preflight text](await/code/preflight.txt),
the hashes in the [async jobs](await/data), and one complete set of
assembly listings per runtime. Each JSON string stores a whole line,
including its line ending. Capture compares all four original files
per runtime before storing one copy. It stops if those differ.
The SHA-256 of the [eight receipts](await/code/receipts) is
`f12b92600ef1d176ca3bcfffb1ad01215401d86cf7fd9643e4be11c10338dca0`.

### Task call counts

The [untimed diagnostic](await/coverage/README.md) uses the eight child
directories from `task-series`. It runs the same benchmark and fixture
code first with the measured core DLL, then with a separately compiled
counter in a copy of the serializer. Use the evidence checkout at
`$proof` and start from `$box`. Use Python 3.12 or later, SDK 11.0.101
and CPUs 2–5. The probe expects the runtime to report one processor on
CPU 2 and four on CPUs 2–5.

```bash
(
  source helpers/common.sh
  unset DOTNET_PROCESSOR_COUNT EnableNet11Benchmarks UseRuntimeAsync
  unset STX_BENCHMARK_PACKAGE_VERSION CustomBeforeMicrosoftCommonProps
  test "$(dotnet --version)" = 11.0.101
  ulimit -c 0
  python3 -I -B "$proof/await/coverage/collect.py" task-series task-sites
  cd task-sites
  cp "$proof/await/Lowering.cs" .
  dotnet run --file Lowering.cs -- \
    {10,11}-{bool-1,enum-1,bool-2,enum-2}-count-2/System.Text.Xml.dll >metadata.csv
  sha256sum visits.json metadata.csv cases.txt *.log >receipts
  sha256sum --check --quiet receipts
)
```

Compare `visits.json` in the fresh directory with the published counts.
Scheduling and regenerated assembly hashes can differ. Keep all files
in their own directory. The archive verifier checks the original
[visits](await/coverage/visits.json) and [metadata](await/coverage/metadata.csv).
The SHA-256 of its [receipts](await/coverage/receipts) is
`6fd5c3509634f02ac1ebf56b6922d263198bb842d05069e3bc4cf4850c20b965`.

### Reversing the P7/P12 and Task host order

The [second comparison](balanced/README.md) uses the four retained
Release host directories for the original workloads. It rechecks all
25 DLLs from each Task host and the six project DLLs recorded by
each P7/P12 host. The other historical DLLs have only the new
[snapshots](balanced/sessions.json). It hashes the 25 assemblies,
the dependency manifest and runtime configuration before and after
each suite. Both sides run their own full application and package graph.
These are historical inputs, including the dependencies that predate
the changes in #653. Keep them isolated from deployed applications.

To repeat with fresh builds, use the [P7/P12 build commands](../p7-p12/method.md#full-aspnet-core-corewcf-and-healthcare-pipelines)
through `--e2e-verify` with both `rev` and `bench` set to
`df6ece1cd9d5a7ffae69a9cf0503b0abcdfe8cdf` and `out=$box/original-post`.
This is the published commit with the tree of the measured local
`87a34ba`. The equivalent tree has the same driver and contracts as
the fixed benchmarks above. Use the two `task-fixed` hosts built
in the preceding section for the other arm. From `$box`, run the
following command.

```bash
lib=benchmarks/System.Text.Xml.IntegrationBenchmarks/bin/Release
python3 -I -B "$proof/balanced/measure.py" repeat --post-label df6ece1 \
  --post10 original-post/net10/$lib/net10.0 --post11 original-post/net11/$lib/net11.0 \
  --latest10 task-fixed10/tree/$lib/net10.0 --latest11 task-fixed11/tree/$lib/net11.0
```

Each suite gets a new process. The 48 CSVs and their logs are ordered
in `repeat/sessions.json`. The [archive check](balanced/verify.py) binds
the published results to the original binaries and commit labels. Fresh
builds have their own identities. Retain them separately.

### Longer JIT warmup

We saw .NET 10 Tier 1 loads during measurement even after 24 workload
warmups. We ran both Task revisions again, on both runtimes, with **96**
warmups. This diagnostic uses fixed [BenchmarkDotNet job settings](https://benchmarkdotnet.org/articles/configs/jobs.html).
It keeps the same target iteration time, the same 24 measurements, all
outliers, the same two launch orders and the original screening rule.
It includes all 20 cases. The [original 160 launches](await/trials.csv)
remain in the original tables.

After the short Task run, reuse its clean checkouts, prepared hosts and
the helper variants produced by `prepare-await.py`. Run the following
without any other timing process.

```bash
python3 -I -B helpers/prepare-extended.py
bash helpers/long-series.sh extended-series 0 8
out=analysis/await/extended
mkdir -p "$out/data"
cp extended-series/data/*.jsonl "$out/data/"
dotnet run --file analysis/await/Lowering.cs -- \
  extended-series/10-{bool-1,enum-1,bool-2,enum-2}/generated/bin/Release/net10.0/System.Text.Xml.dll \
  extended-series/11-{bool-1,enum-1,bool-2,enum-2}/generated/1/b/System.Text.Xml.dll \
  >"$out/children.csv"
dotnet run --file analysis/await/CheckImages.cs -- task-series extended-series >"$out/images.csv"
python3 -I -B analysis/tiers/trace.py extended-series extended-jit --extended
for group in 10-bool 10-enum 11-bool 11-enum; do
  mkdir "$out/$group"
  cp "extended-jit/$group"/*.json "$out/$group/"
done
python3 -I -B analysis/await/extended.py --history "$reference" --create
```

The [comparison](await/extended.py) checks the original revision,
parent executable, BenchmarkDotNet version and digest, inputs, native
output, [child assemblies](await/extended/children.csv) and
[image comparisons](await/extended/images.csv). The .NET 11 serializer
and benchmark host DLLs matched byte for byte. The .NET 10 children
embedded different BenchmarkDotNet job directories in their PDB paths.
We retained the original comparison failure and used
[CheckImages.cs](await/CheckImages.cs) to verify the differences.

On .NET 10 the helper reads the module metadata and
[debug directory](https://learn.microsoft.com/dotnet/api/system.reflection.portableexecutable.pereader.readdebugdirectory)
and checks six values at their declared offsets. It compares the
complete images after clearing only the COFF timestamp, module
version ID, CodeView timestamp, CodeView GUID, six-byte job token in
the PDB path and PDB checksum in memory. It also compares all method
IL separately. The archived data include both file digests and the
checked digest. This does not change any binary on disk. Each .NET 10
image pair differed in 74 or 78 bytes. The generated launchers carry
the changed job specification. We check their identities separately
and make no equivalence claim about them. The [event records](await/extended/events.csv)
come from 16 separate instrumented launches on the retained children.
The event parser checks 96 warmup and 24 workload intervals per launch.
Thread adjustments and code loads between iterations have separate columns.
The extended series ran later. Timing differences alone cannot separate
warmup length from changes in host conditions.

### Streaming numeric elements

The [direct study](stream/README.md) and [HTTP runs](stream/http/medians.csv)
use the revision after the Task awaits. The collector reads the original
Task application with updated fixtures on each runtime. The comparison
changes only the serializer DLL in the probe process. Full application
runs rebuild the entire stack. Keep the `task-current` hosts from the
earlier step and build these six hosts from the same driver source trees.

```bash
stream_rev=42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82
git -C "$repo" worktree add --detach "$box/stream-product" "$stream_rev"
mkdir -p analysis/stream/serializer/data analysis/stream/repeat analysis/balanced
cp -R "$proof/stream/"{*.py,Probe} analysis/stream/
cp "$proof/balanced/"*.py analysis/balanced/
stream_hosts=()
for spec in "fixed10 fixed 10 off" "fixed11 fixed 11 both" \
            "current10 current 10 off" "current11 current 11 both" \
            "core11 current 11 core" "off11 current 11 off"; do
  read -r name harness n lowering <<< "$spec"
  stream_hosts+=("stream-$name")
  bash helpers/pipeline-host.sh "stream-$name" stream-product "$stream_rev" "$harness" "$n" "$lowering"
done
bash helpers/pipeline-load.sh stream-load "$stream_rev" "${stream_hosts[@]}"
lib=tree/benchmarks/System.Text.Xml.IntegrationBenchmarks/bin/Release
python3 -I -B analysis/stream/collect.py order-control "$after_task" \
  "task-current10/$lib/net10.0" "task-current11/$lib/net11.0" "$proof/attributes/probes/Trace"
python3 -I -B analysis/stream/collect.py order-pairs "$after_task" \
  "task-current10/$lib/net10.0" "task-current11/$lib/net11.0" "$proof/attributes/probes/Trace" \
  --candidate "$stream_rev" "stream-current10/$lib/net10.0/System.Text.Xml.dll" \
  "stream-current11/$lib/net11.0/System.Text.Xml.dll"
for dir in order-control order-pairs; do
  (cd "$dir" && sha256sum sessions.json *.csv *.log *.jsonl *.nettrace *.counts >final.sha256)
done
bash helpers/pipeline-timings.sh stream-http "$stream_rev" "${stream_hosts[@]}"
python3 -I -B analysis/stream/http.py --project stream-product --history "$reference" \
  --capture stream-http stream-load --create
```

The [direct verifier](stream/probe.py) binds the reported issue to the
first capture digest and checks both application receipts. It verifies the
order hashes, reconstructs the scalar XML bytes, checks each sample count
and reconstructs the stack records in their original order.
The [paired data](stream/trials.csv) and [trace counts](stream/samples.csv)
come from different runs. Fresh captures have different digests. Keep their
raw logs, traces and manifests separate from the archived study.

To reproduce the [second set of alternating-order runs](stream/repeat/summary.csv),
reuse `original-post` above. Set `lib` again as shown below.

```bash
lib=benchmarks/System.Text.Xml.IntegrationBenchmarks/bin/Release
python3 -I -B analysis/balanced/measure.py stream-repeat --stream --post-label df6ece1 \
  --post10 original-post/net10/$lib/net10.0 --post11 original-post/net11/$lib/net11.0 \
  --latest10 stream-fixed10/tree/$lib/net10.0 --latest11 stream-fixed11/tree/$lib/net11.0
```

The same [serializer jobs](#serializer-jobs) ran again at `42e0f4a`.
Use the commands in that section with `product=$stream_rev`, unique
checkouts and fresh job and archive names. Keep the capture schema's
`combined` case set for both 372-case sweeps. Direct the capture output
for all full and selected jobs to `analysis/stream/serializer/data`,
including `--dest analysis/stream/serializer/data` for `secondary.py capture`.
Restore the combined `product` value before other jobs.
The [verifier](stream/serializer.py) requires the exact streaming commit and
tree, 744 full cases, both calibrated jobs and any diagnostic repeats. It
checks that the two revisions use identical inputs and that benchmark jobs
never overlap. Only the new tables use the `stream` label.

### ITI-38 warmup check

The latest .NET 11 SOAP 1.2 run had a large spread for the generated
50-result TEFCA document query. We retained the original result.
The [sensitivity study](stream/iti38/README.md) repeats the entire
healthcare suite in fresh processes. We made a separate build from
the same commit and changed only the ITI-38 SOAP warmup count to read
an integer from a file before entering the measurement helper. The
two diagnostic arms use the same compiled driver. They differ in the
contents of that file. Each starts from the 28 Release DLLs and the
dependency and runtime configuration files of the unmodified arm, then replaces
the integration benchmark DLL. A third arm keeps the unmodified host.
Use Python 3.12 or later for the archive extraction.

```bash
mkdir -p analysis/stream/iti38
cp "$proof/stream/iti38/"*.py analysis/stream/iti38/
source helpers/common.sh
(
  n=11
  mode=both
  source helpers/async-env.sh
  lib=benchmarks/System.Text.Xml.IntegrationBenchmarks/bin/Release
  python3 -I -B analysis/stream/iti38/measure.py tefca-repeat \
    --project stream-product --retained stream-current11/tree/$lib/net11.0
)
```

The [collector](stream/iti38/measure.py) runs six orders and three
arms. Each arm runs first, second and third twice. The driver always
runs native, reflection and generated serializers in that order within
a process. A longer warmup in an earlier serializer can affect the
others. The [check](stream/iti38/verify.py) verifies all 69 cases per
process against the archived current-input run, including message
sizes and request counts. Fresh builds and their receipts need separate
output paths. The built-in checks refer to the archived host identities.

#### Checking runtime activity

A [second experiment](stream/iti38/events.py) keeps both diagnostic
hosts from the first experiment. It compares 50 and 2,048 warmups
with tiered compilation enabled and disabled. Each of the four
configurations ran four times untraced, once in each position. The
runtime flag for tiering is the only environment override that differs.
Disabling tiering also changes how the runtime applies dynamic PGO.

```bash
python3 -I -B analysis/stream/iti38/events.py tefca-controls \
  --project stream-product --prior tefca-repeat
cp -R "$proof/stream/iti38/ReadEvents" analysis/stream/iti38/
python3 -I -B analysis/stream/iti38/events.py tefca-events \
  --project stream-product --prior tefca-repeat --trace
```

The eight diagnostic processes use an instrumented build with four
markers per serializer. The first two enclose warmup. The third goes
just before the allocation and time counters. The fourth follows the
last GC counter. The gap includes forced collection. The event interval
includes the small cost of reading the counters on either side of the
timed loop. The [EventPipe reader](stream/iti38/ReadEvents/Program.cs)
checks the loaded files and records JIT method loads, worker adjustments
and GC starts by interval. Counts include the entire process. A Tier 1
load records the arrival of code. It cannot tell us how often the code
executed or how much time the compiler used.

The [verifier](stream/iti38/verify-events.py) checks the retained
[process records](stream/iti38/control/trials.csv) and
[event summaries](stream/iti38/control/events.csv). The published
[timing comparisons](stream/iti38/control/summary.csv) use only the
16 untraced processes. They are separate from the six warmup pairs
and the original measurements. The verifier uses the archived binary
identities. Keep fresh captures separate.

### Extended warmup on all 38 workloads

The [sensitivity analysis](warmup/README.md) uses the updated inputs on
`42e0f4a`. The [collector](warmup/measure.py) copies the Release hosts
from `stream-current10` and `stream-current11` and replaces only
`System.Text.Xml.IntegrationBenchmarks.dll` with the driver from
`265c075`. This keeps the library, dependencies, contracts, dependency
manifest and runtime configuration the same as the main measurements.
The two policies within each runtime run exactly the same binaries.

Use the [benchmark instructions](../../PERFORMANCE.md#checking-http-warmup-sensitivity)
to compare a single suite. To repeat the full study after the streaming
runs above, start in `$box` with the earlier hosts. Use a fresh directory
for the new driver. The commands below require the same SDK, Python and
runtime controls as the earlier HTTP runs.

```bash
driver=265c075087c2a3818509a5fd5ec43dbf5c27bfdc
git -C "$repo" worktree add --detach "$box/http-driver" "$driver"
app=System.Text.Xml.IntegrationBenchmarks
lib=benchmarks/$app/bin/Release
mkdir analysis/warmup
cp "$proof/warmup/"*.py analysis/warmup/
(
  cd http-driver
  unset EnableNet11Benchmarks UseRuntimeAsync CustomBeforeMicrosoftCommonProps
  dotnet build "benchmarks/$app" -c Release -m:4
  dotnet build "benchmarks/$app" -c Release -m:4 -p:EnableNet11Benchmarks=true -p:UseRuntimeAsync=true
)
python3 -I -B analysis/warmup/measure.py warmup-runs \
  --host10 stream-current10/tree/$lib/net10.0 --host11 stream-current11/tree/$lib/net11.0 \
  --driver10 http-driver/$lib/net10.0/$app.dll --driver11 http-driver/$lib/net11.0/$app.dll
```

The first policy uses only the fixture's usual count. The second adds
`--min-warmup-ms 2000`, retaining the original minimum count, worker
count, GC boundary and measured requests. In four rounds each policy
ran first twice per runtime. The three suites get separate processes
and repeat the original verification calls. The [archive check](warmup/verify.py)
restores each suite CSV with its original header, verifies the digest,
and checks the per-row minimum, request count, payload lengths and
runtime. The [run manifest](warmup/sessions.json) binds the historical
binaries. Keep separately built drivers and captures in their own
directory. The verifier uses the two archived driver digests.

### FHIR POST allocations and live graphs

Use the [allocation probe](directory-read/README.md) with the two
updated-input hosts from the Task study. It references the exact
serializer, ASP.NET Core adapter and FHIR contracts in those builds.
The probe checks assembly location and SHA-256 before warming each
process. The [driver](directory-read/study.py) runs independently of the
full HTTP suite.

```bash
lib=benchmarks/System.Text.Xml.IntegrationBenchmarks/bin/Release
python3 -I -B "$proof/directory-read/study.py" --collect directory-study \
  task-current10/tree/$lib/net10.0 task-current11/tree/$lib/net11.0
```

Each data point comes from a new process on CPU 2 with workstation GC,
one advertised processor and tiering disabled. The probe reuses the
serialized input, metadata and formatter, holds the deserialized graphs
until after a collection and releases them for a second check.
See [the raw counters](directory-read/trials.csv) for all three trials,
including the heap size before reading and after clearing the roots.
The measurements apply to in-memory reads with synchronous completion.
The Kestrel comparison runs independently with the full process settings.

### Other benchmark projects

The document suite covers ITI-41 and ITI-43. The JSON suite compares direct
conversion with the object intermediary for batches of 1, 50, 500 and 5,000
items. Its generated BenchmarkDotNet job can contain different binary builds
from the launcher. The [check](special/json_check.py) inspects the source
version strings, records both sets of hashes, checks all process exits and
runs the benchmark application's verification switch in the retained job
directory after measurement.

```bash
bash helpers/time-doc.sh milestone-integration documents "$product"
bash helpers/time-json.sh milestone-integration json-results "$product"
python3 -I -B analysis/special/json_check.py --capture milestone-integration json-results
```

The project also has focused [frame](../p10/FrameCost/README.md),
[pipe](../p10/pipes/README.md), [streaming document](../p13/streaming/README.md),
[SOAP boundary](../p15/interop/README.md), [transcoding](../p15/encoding/README.md),
[HTTP model binding](../p15/mvc/README.md) and [one-CPU GC pressure](../p15/segments/README.md)
drivers. Their data shapes and memory counters differ from the 38-workload suite.
Do not pool their measurements with Kestrel rates.

### Focused workloads and direct controls

The [focused tables](special/results) use the benchmark for each feature.
We checked the two historical baselines against the [write study](../p15/encoding/data/write-merged/base/identity.txt)
and [pressure inputs](../p15/segments/pressure-f.json). An earlier write
attempt used `0cd6a21`, a Directory revision from before #576. Its
UTF-16LE output had an extra two-byte BOM. The wire check stopped on
4,098 bytes instead of 4,096. We retained the failure and discarded
the partial measurements. The complete rerun uses `b070f45` with the
same exact-byte check.

The Directory model also changed in #647. With 50 entries, the new UTF-8
document measures 134,380 bytes compared with the original 86,353.
With 500 entries it measures 1,342,205 bytes compared with 861,846.
Using each revision’s fixtures here would measure a different message.
The [write runner](runner/write-pair.py) checks the original probe hashes
and copies the contracts from the `b070f45` Git tree to a private directory.
It changes two project references so each phase builds these same contracts
with its own serializer and source generator. The HTTP project also comes
from each revision. The same driver checks every byte before and after
measurement. After the final check it also hashes the emitted bytes.
The [base](special/results/write-base.csv) and
[candidate](special/results/write-candidate.csv) must match for all 224
cases, including the original byte counts. The FHIR bridge and service
tests continue to use the expanded contracts.

Before the pressure run we used `00b42f1`, the
original baseline in `pressure-f.json`. The pressure workload measures
the full change since the MVC fixes.
The [capture script](special/supplement.py) checks the case identities against
the original drivers, run order, hashes and product identity. For the six
document runs it also rebuilds all 144 observations from the individual reports.
The other tables retain their summaries and receipts. To collect fresh results,
continue in `$box` after the document and bridge measurements. Use Python with
`lxml==6.2.1`. The Linux network namespace checks require `unshare` with user
namespaces and `ip`. MHD fixture checks require `pdfinfo`. The MHD step rebuilds its synthetic fixtures and Release
host. The [separate MHD checks](../../../tools/MhdRetrieval/README.md) cover the validator.

```bash
for pair in \
    before=f11b2b47c57c547773fb96b993651ffe81dc36b8 \
    p12-read=2700259e03b7e5249808c1904925bc8e0b1df56d \
    p15-http-write=6886f6183e07a16044ca901ca066e39a55807505 \
    p12-write=b070f45b3cf88cceec92ad87d080202a980e2ce5 \
    p15-mvc=00b42f18577075bbb9bc726929b36f092f219f25
do
    git -C "$repo" worktree add --detach "$box/${pair%=*}" "${pair#*=}"
done
inputs=(documents=documents integration=bridge-compression)
for scope in frames pipes stream interop mvc core read write pressure mhd
do
    bash helpers/focused-current.sh milestone-integration "run-$scope" "$product" "$scope"
    inputs+=("$scope=run-$scope")
done
python3 -I -B analysis/special/supplement.py --project milestone-integration --capture "${inputs[@]}"
```

For a same-driver comparison with the P7/P12 product, the [direct probes](special/direct)
run in the order post, combined, combined, post. They reuse the original caller
source. The SOAP probe compiles separately for each revision because the
internal CoreWCF part descriptor changed. The controls cover serializer and MVC
calls, text values, loopback MVC and isolated SOAP bodies and headers. Keep
each control's allocation counter and GC settings separate. The script disables
NuGet auditing for its historical and matched builds. It turns off tiering
for the direct calls on CPU 2, text on CPU 3 and loopback MVC on CPUs 0, 1,
3 and 5. The dedicated SOAP probe enables tiering on CPU 10 and limits the
managed heap to 128 MiB.

```bash
bash "$proof/special/direct/measure.sh" milestone-integration "$product" direct
python3 -I -B "$proof/special/direct/verify.py"
python3 -I -B "$proof/special/direct/verify.py" direct/logs direct-check
diff -ru direct/tables direct-check
```

### Additional CoreWCF SOAP exchanges

Four focused drivers cover [deferred ITI-55](../p14/deferred/README.md),
[synchronous ITI-55](../p15/xcpd/README.md), [XUA](../p15/xua/README.md) and
[document metadata](../p15/metadata/README.md). They run on CPUs 4–7 with
workstation GC. Each one rotates the stock, reflection and generated services
over three trials on both runtimes. The XUA and metadata drivers explicitly disable
auditing for their timing builds. See the [separate dependency audit](verification/README.md).

Use the [combined observations](special/health/measurements.json) and
[latest observations](special/health-current/measurements.json) with
[health.py](special/health.py) to reproduce the tables. These are separate
runs of identical probes in the same order. We checked that the contracts,
scenarios and measurement scripts matched across the two revisions. The
runs can show the aggregate difference across the SOAP, Task and streaming
changes. Timing includes host variation. For a fresh measurement, continue
in `$box` after creating the combined checkout. Run the drivers serially.

```bash
mkdir healthcare
for suite in deferred xcpd xua metadata
do
    bash helpers/health.sh milestone-integration "$product" "$suite" "healthcare/$suite"
done
python3 -I -B analysis/special/health.py --project milestone-integration --capture healthcare
current=42e0f4ae15cdff92b66fd3214c0cf559b7fe0a82
git -C "$repo" worktree add --detach "$box/health-product" "$current"
git -C health-product diff --exit-code "$product" -- \
    docs/evidence/p14/deferred docs/evidence/p15/{xcpd,xua,metadata} \
    benchmarks/System.Text.Xml.Healthcare.Contracts \
    tests/System.Text.Xml.CoreWCF.Tests/{TefcaSoap12Tests,XdsWire,XdsGateway}.cs
mkdir healthcare-current
for suite in deferred xcpd xua metadata
do
    bash helpers/health.sh health-product "$current" "$suite" "healthcare-current/$suite"
done
python3 -I -B analysis/special/health.py --project health-product --current --capture healthcare-current
```

The [deferred study](special/health/deferred.csv) measures 1,024 discoveries
per trial and mode on each runtime. Each discovery entails two HTTP exchanges,
including the callback. Its p95 latency is for a pair of discoveries. The other
drivers measure 1,024 requests per scenario. [Synchronous discovery](special/health/xcpd.csv)
has four seeds, [XUA](special/health/xua.csv) has three purpose codes, and
[metadata](special/health/metadata.csv) covers eight scenarios. Median allocation
and rate are per operation. Collection counts are sums across the three trials.
Do not add these totals to the 38-workload suite.

### Separating the deferred client and service

The [same-mode comparison](special/health-current/deferred.csv) selects
both the gateway formatter and functions in the test client with the same
argument. In the [client](../../../tests/System.Text.Xml.CoreWCF.Tests/XcpdWire.cs),
`Write` constructs an XML tree from a DTO. `Read` converts an acknowledgement
tree back into a DTO. The library modes and stock mode use different
intermediate representations. Process-wide counters include that work.

The first attempt built the diagnostic program in a different output path.
Three dependency DLL hashes per runtime differed between builds, so we
stopped before timing. The [control driver](runner/deferred-control.py)
now stages two fresh launch directories, each with the same dependencies.
Only `Sequence.dll` differs. It compares the runtime configuration and
dependency graph before launch, and checks all output hashes again at the end.

That rerun stopped at the eleventh process. The stock gateway returned a
query object with null name parts. Passing the response to the reflection
writer failed before the callback request. We kept those partial results
separate and reproduced the failure with both writers and both runtimes.
See [the cause and regression tests](special/name/README.md) for #668.
The final measurement uses `13b6090`. Its serializer and CoreWCF sources
match `42e0f4a`. The change handles missing name parts in a sample contract.
The program copies the benchmark into
the new results directory and passes separate mode arguments to the existing
gateway setup and client pair. It preserves the messages, callback order,
acknowledgement checks, limits, warmup and measured loop. Each of the
nine combinations runs on both runtimes in three rounds. Each combination
appears once in each third of a round across the three rounds. The two
runtime orders alternate within each three-combination group.

```bash
git -C "$repo" worktree add --detach "$box/health-name" 13b60908790f805892ec8c17535f8789a0ae1038
git -C health-name diff --exit-code "$current" -- src
python3 -I -B helpers/deferred-control.py health-name deferred-control
mkdir analysis/special/deferred analysis/runner
cp helpers/{deferred-control.py,ClientCosts.cs} analysis/runner/
cp deferred-control/{files.json,observations.jsonl} analysis/special/deferred/
python3 -I -B analysis/special/deferred.py --project health-name --create
```

The second build includes [thread counters](runner/ClientCosts.cs).
Each counter covers synchronous work. We clear the counters after
warmup and divide the totals by 1,024 discoveries. There are two
calls each to `Write` and `Read` in a discovery. Array serialization,
the stream copy and XML tree loading are nested in `Write`. Building
the string and UTF-8 input is nested in `Read`. Client request and
reply sizes are the sums of entity bytes on both HTTP exchanges.
Each combination has one separate diagnostic process per runtime.
Use [these observations](special/deferred/components.csv) for attribution
and the [first build](special/deferred/summary.csv) for performance.
The [replay script](special/deferred.py) checks original source
transformations, driver digests, the packaged output manifests,
schedule, counts, intervals and component totals.
