# Lower allocations on the XCPD binding path

Follow-up to the [synchronous patient discovery measurements](../xcpd/README.md).
Baseline `799c493` and candidate `4e730a9` use the same four outcomes, wire sizes,
client validation and loopback Kestrel / CoreWCF SOAP 1.2 pipeline. Both use
Release, SDK 11.0.101 on Linux x64, Ryzen 9 5900X, affinity 4–7, four advertised
processors, workstation GC, tiered compilation and PGO, one request in flight.
Allocation includes the client, server and checks. Generated metadata on this
profile still exercises converters and ordinary object binding.

## Longer warm-up on .NET 11.0.1

Six fresh paired processes per mode for the match case. Each process parses
a preflight, warms for 8,192 exchanges and measures another 8,192. This gives
294,912 measured requests. Each reuses the request template with a new
WS-Addressing ID and checks response bytes. Medians are across processes,
including the median of per-process p95. Collections are sums over the
measured intervals for that row. Each value is baseline → candidate.

|Mode|B/op|Requests/s|p95 ms|Gen 0|Gen 1|Gen 2|
|---|---:|---:|---:|---:|---:|---:|
|Stock control|54,092 → 54,009|3,106 → 3,210|0.514 → 0.472|160 → 159|2 → 1|0 → 0|
|Reflection|60,142 → 52,245|3,618 → 3,613|0.406 → 0.400|175 → 154|2 → 2|0 → 0|
|Generated|60,149 → 52,183|3,563 → 3,645|0.429 → 0.411|176 → 155|2 → 3|0 → 0|

Both binding modes allocated less in every pair, down about 13% by median.
Generated throughput fell in three pairs and rose in three. Reflection fell
in two pairs. Stock throughput moved by 3.3% despite unchanged stock code.
The timing differences are inconclusive. The large change in absolute rates
relative to short runs is consistent with warm-up sensitivity. These runs
do not isolate tiering or establish a cause.

## Four-outcome trials

Three process pairs per mode and runtime. Each runs match, no match, unknown
community and busy in that order with 512 warm-ups and 1,024 measurements
per outcome. Total of 147,456 measured requests. Median B/op follows.

|Runtime|Outcome|Reflection|Generated|
|---|---|---:|---:|
|10.0.8|Match|60,892 → 52,923|61,115 → 53,736|
|10.0.8|No match|53,079 → 45,893|53,606 → 46,708|
|10.0.8|Unknown community|56,051 → 48,476|55,926 → 48,559|
|10.0.8|Busy|55,089 → 47,731|55,152 → 47,691|
|11.0.1|Match|61,188 → 53,530|61,070 → 53,435|
|11.0.1|No match|53,219 → 45,817|53,149 → 45,902|
|11.0.1|Unknown community|55,669 → 48,215|55,686 → 48,154|
|11.0.1|Busy|55,334 → 47,903|55,370 → 47,887|

Short-run .NET 11 generated match throughput went from 1,850 to 1,615
requests/s and stock from 2,991 to 2,707. See `summary.py` for the remaining
timings, paired directions and collections. Mode order rotates and first
checkout alternates in both trials.

## Locating the allocations

A separate `dotnet-trace collect --profile gc-verbose` pass sampled all four
outcomes per process, including startup and warm-up. Twelve traces had zero
reported lost events. Counts below are allocation ticks with the corresponding
type and nearest System.Text.Xml frame for .NET 11 generated mode. They are
samples, so zero cannot rule out rare allocations. The byte measurements
above come from untraced process-wide GC counters.

|Site and type|Before|After|Change|
|---|---:|---:|---|
|ReadObject presence array|90|0|Track the first 64 slots inline|
|ReadObject property enumerator|96|0|Traverse the cached property array|
|ReadObject collection builder map|40|1|Hold the first builder inline, spill for additional builders|
|WriteElementCore display class|112|0|Move derived-type lookup out of the common path|
|CoreXmlSubtreeReader.ReadContentAsString delegate|76|0|Reuse static callbacks|

## Reproduction

Use clean checkouts of the two revisions, .NET 10 and 11 runtimes, the
specified SDK, Linux taskset, Python 3.10+ and dotnet-trace on PATH. From
this directory verify the archived results or repeat to fresh external
directories. `summary.py` accepts a path to the sibling xcpd directory when
used with an external copy of this folder. For fresh comparisons copy the
scripts and probe manifest to a new folder and use the two output paths
under its `data` folder as shown below.

~~~bash
sha256sum -c probe.sha256
python3 -I -B summary.py
mkdir -p "$run/data"
cp -R Trace *.py *.sh probe.sha256 "$run/"
bash pair.sh "$base" "$candidate" "$run/data/pair" 4-7
bash focus.sh "$base" "$candidate" "$run/data/focus" 4-7
python3 -I -B "$run/summary.py" "$PWD/../xcpd"
~~~

The sample manifests cover the timed CSVs, commit/tree and SDK identities
and application assembly manifests. The trace hashes identify the separate
local captures. The repository includes reductions and loss counts only.
Repeat the trace stage to inspect the raw allocation stacks.

## Allocation regression control

The suite's former flat-root check compared a single operation per type after
one warm-up and required a difference of at least 100 bytes. It failed in a
full Release run at `6af0421` on both targets, including 2,784 B flat versus
2,504 B nested on one target. The same production sources passed the check
in a previous full run. A separate allocation probe showed the default
options now select the reflection fast plan for **both** models and bypass
the general writer's cycle tracking. The single-operation difference is
sensitive to setup and cannot measure whether a HashSet was created.

Three fresh processes per target per revision, with flat first, gave these
thread allocation counts in bytes. Baseline `799c493` and candidate `6af0421`
agreed in all 12 processes.

|Runtime|Call 2, flat / nested|Calls 3–65, flat / nested|
|---|---:|---:|
|10.0.8|3,224 / 3,360|64 / 144|
|11.0.1|3,232 / 3,368|64 / 144|

The test retains default wire checks. It now exercises the general writer
with cycle handling enabled, checks the two metadata flags and absence of
fast plans, omits the null child to avoid measuring extra XML, warms 16
pairs, and keeps the 100 B/op minimum difference over 64 calls. The
standalone diagnostic also has a general writer control with the default
nil child emission. Only its first, flat-first default pass models the
old invocation order.

After building each checkout in Release, run from this folder using a
different external directory per checkout. Repeat the process invocation
three times per runtime.

~~~bash
dotnet build Flat -c Release -p:Inputs="$source_root/src/System.Text.Xml/bin/Release" --artifacts-path "$artifacts"
for n in 10 11; do
  dotnet "$artifacts/bin/Flat/release_net$n.0/Flat.dll"
done
~~~
