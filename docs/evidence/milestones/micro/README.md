# Serializer benchmarks

Use [Changes by case](changes.md) for the allocation and throughput summary.
[Flat objects](flat.md) shows the original byte array and borrowed stream
scenarios from the project README, including P4 where the inputs match.
The [end-to-end HTTP results](../README.md) include more work per request.

## What the runs measure

The [combined tree](product.txt) is the full milestone integration at
`fc8ac49`. Later SOAP reader changes stayed in the CoreWCF adapter.
We tested the change to Task awaits separately, with both
[24 and 96 warmups](../await/README.md). After applying that change and
[removing temporary numeric strings](../stream/README.md), we ran the full
suite and calibrated jobs again on `42e0f4a`. The table below links each
study separately.

| Run | What to use it for |
| --- | --- |
| [Full suite](full.csv) | All cases, operation counts in the raw logs, managed bytes, GC, mean time, variation and throughput |
| [Latest sweep](../stream/serializer/full.csv) | The same 372 cases per runtime on the streaming reader revision |
| [Latest comparison](../stream/serializer/changes.csv) | Combined → streaming, matched inputs on both full sweeps and both calibrated jobs |
| [Latest fresh processes](../stream/serializer/fresh.csv) and [loops](../stream/serializer/loops.csv) | Additional controls on the streaming reader |
| [Latest calibrated jobs](../stream/serializer/default.csv) and [inventory](../stream/serializer/runs.csv) | 32 flat and borrowed-stream observations and their process receipts |
| [Change by revision](history.csv) | The same case before #584, at #587, after P7/P12 and after integration, with the reason for each exclusion |
| [DefaultJob](default.csv) | 128 independently calibrated flat and borrowed-stream observations |
| [Fresh processes](fresh.csv) | First calls, graph retention and token peak memory |
| [Repeated loops](loops.csv) | Text, write cost and token drivers with their own iteration policies |
| [Runtime async](async-pairs.csv) | Off, serializer only and both serializer and driver, with six paired trials |
| [Async trials](async.csv) | Individual warmup, allocation, GC and timing observations for each mode |
| [JIT trace windows](../tiers/events.csv) | Code loads in separate instrumented launches |
| [Run inventory](runs.csv) | Version, job, time interval and binary and report digests |
| [Archived data](data) | Iteration series, preflight digests, GC counts and host identities |

The original comparison contains **2,946 observations**. Each runtime has three
367-case sweeps and a 372-case combined sweep. The combined sweep adds
five attribute-count cases. The final two sweeps add **744**, giving
**3,690** observations across ten full runs. These totals exclude
DefaultJob, diagnostic repeats, async controls and secondary probes. The fixed job used 24 warmup and 24
measurement iterations with a target of 250 ms per iteration.
BenchmarkDotNet adjusted for overhead and retained outliers.
All 160 calibrated observations met the sample and variation thresholds
without diagnostic repeats. The .NET 11 build uses 0.16.0-preview.2. The .NET 10 build uses 0.15.8.
Compare changes within one runtime because the engine also differs.

## What we can compare

The workloads include native controls and both System.Text.Xml execution
paths. A benchmark can report zero allocated bytes after caches and pools
warm up. That says nothing about the cost of starting a process, cached
contracts retained by the application or allocations made by its HTTP host.
A stable B/op can coexist with a different peak RSS.

The [original verifier](verify.py) matches family, method and parameters, checks
preflight digests and document units and compares the original .NET 10
P7/P12 observations against the existing [archive](../../p7-p12/README.md).
It excludes the five sequence cases that cross the benchmark callback fix
in #591 and the .NET 10 native reads that cross the end-of-input change
in #651. Cases without a single wire size remain in the full results.
For timings, the summary requires at least 12 retained results and a sample
coefficient of variation no higher than 5% on both sides. These cutoffs
are screening rules. No statistical significance or performance guarantee
is implied.

A read-only repository search overlapped part of the .NET 11 pre-run
`MixedNamespaceBench` family. We repeated all eight cases in isolation.
Allocation matched in all eight. Variation fell from 17.16% to 1.15%
on generated writes and from 6.67% to 1.21% on reflection writes.
The [two runs](mixed.csv) remain in the record. The history excludes
timing comparisons involving those eight pre-run rows, with no
substitution of the faster or less variable measurement.

The [final verifier](../stream/serializer.py) checks the two new
runs against the combined case list, preflight hashes and the original
benchmark engines. The [new records](../stream/serializer/data) reuse
the `combined` case schema, with the streaming revision checked against
its own commit and tree. A change since the combined run includes the
Task awaits as well as the new reader. [Direct order comparisons](../stream/summary.csv)
isolate the final serializer update.

See [the method](../method.md) for driver changes, runtime flags, CPU
affinity, build identity and reproduction instructions.

## Runtime async and JIT activity

The [three-way comparison](async-pairs.csv) isolates where we enabled
.NET 11 runtime async on the combined tree `fc8ac49`. In `off` the
serializer and benchmark host both use conventional lowering. In `core`
only the serializer uses runtime async. In `both` the benchmark code
uses it too. The [Task overload experiment](../await/README.md) instead
keeps the compiler configuration fixed and changes source code.

We ran all six possible orders of the three configurations. Each of
the [360 measurements](async.csv) includes 24 warmup and 24 timed
iterations. This table shows median B/op over six runs per
configuration. The time column uses the median of the six paired
changes in mean ns/op from `off` to `both`. A negative time change
means a faster result.

| Operation | Off | Core | Both | Time change |
| --- | ---: | ---: | ---: | ---: |
| Generated flat write | 1,128 | 1,128 | 1,056 | −14.58% |
| Generated long text write | 1,000 | 1,000 | 928 | −0.17% |
| Scalar read, 1 repetition | 16,392 | 16,320 | 16,248 | −35.91% |
| Scalar read, 2,000 repetitions | 137,562 | 137,490 | 137,418 | −55.52% |
| Deferred scalar read | 19,847 | 19,120 | 19,055 | −42.30% |
| Suspended scalar read | 17,720 | 17,408 | 17,415.5 | −40.04% |
| Suspended generated flat write | 1,656 | 1,848 | 1,920 | −4.66% |
| Suspended generated flat flush | 2,224 | 2,560 | 2,632 | −0.61% |
| Suspended public token read | 165,275.5 | 165,280 | 165,430.5 | +1.66% |
| Suspended public token write | 19,651.5 | 19,725.5 | 19,797.5 | −10.35% |

Generated rows use the default context. Across all 20 cases, including
the two native controls, 17 paired median times fell. Ten paired median
allocation changes were negative and ten positive. Medians of paired
differences can differ from the difference of the two medians.

For flat and long text writes, the 72 B/op reduction appeared only
when the benchmark code also used runtime async. For the suspended
generated flat write, enabling it just in the serializer already cost
192 B/op. For a suspended flush that increase was 336 B/op. The full
configuration added a further 72 B/op on each of those two workloads.
The read results make the opposite tradeoff. The deferred read saved
792 B/op in the full configuration and its mean time fell in all six
pairs. A service's mix of reads, completed writes and writes that
actually suspend matters when choosing a compiler setting.

### What was still compiling?

We launched four selected workloads again under each configuration
with the original generated jobs, tracing just these separate
processes. The [event table](../tiers/events.csv) contains 288 warmup
and 288 measurement intervals. It also counts events between
iterations separately. These are optimized Tier 1 method loads in
the whole process during the indicated intervals.

| Setting | During warmup | During measurements | During measurements in System.Text.Xml |
| --- | ---: | ---: | ---: |
| Off | 940 | 364 | 0 |
| Core | 778 | 515 | 0 |
| Both | 788 | 189 | 0 |

Optimized code was still loading during measurement. Of the 1,068
Tier 1 loads across measurement intervals, 350 occurred in the native
token read. There were also 127 worker adjustments in those intervals.
The traces do not establish that compilation caused a particular
timing difference. The 96-warmup runs in the [Task study](../await/README.md#what-changed-after-96-warmups)
used different revisions. See the [measurement procedure](../method.md#runtime-async-and-jit-warmup)
for the flags and evidence requirements.
