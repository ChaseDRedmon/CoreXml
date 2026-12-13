# Task awaits in streaming XML

[#659](https://github.com/ChaseDRedmon/System.Text.Xml/issues/659) changes
the argument to `Task.ConfigureAwait`. A value of `ConfigureAwaitOptions.None`
avoids a request to resume on the captured context and keeps exception
propagation. Both target frameworks support this overload on
[Task](https://learn.microsoft.com/dotnet/api/system.threading.tasks.task.configureawait?view=net-11.0)
and [`Task<TResult>`](https://learn.microsoft.com/dotnet/api/system.threading.tasks.task-1.configureawait?view=net-11.0).

## Which calls changed

The issue used `f11b2b4` as its reference. There are 564 matching source lines
and 601 calls. Some expressions contain two awaits. On the updated base
`455eb8b` there are 636 matching lines and 673 calls including two newer
libraries. The table counts each position once across target frameworks.
The generator column counts emitted calls in seven templates.

| Revision | Task | `Task<T>` | ValueTask | `ValueTask<T>` | Async disposal | Async enumeration | Generator |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Issue `f11b2b4` | 13 | 43 | 238 | 292 | 5 | 3 | 7 |
| Before `455eb8b` | 20 | 38 | 288 | 313 | 5 | 2 | 7 |
| After `2d8eb59` | 20 | 38 | 288 | 313 | 5 | 2 | 7 |

Only the first two columns changed overloads. The updated base has 25 Task
calls in the serializer, 24 in HTTP, five in MVC, two in the .NET 10 JSON
bridge and two in .NET 11 compression. Each target compiles 56 of the 58.
See the [per-file audit](audit.csv) and Roslyn results for the
[issue](bindings/prior.csv), [parent](bindings/base.csv) and
[candidate](bindings/new.csv).

The other 608 source calls retain the Boolean parameter. The generator emits
two awaits for large Base64 writes, two chunk flushes, one final flush and
two calls to generated pipe bodies. Each returns
[ValueTask](https://learn.microsoft.com/dotnet/api/system.threading.tasks.valuetask.configureawait?view=net-11.0)
or [`ValueTask<TResult>`](https://learn.microsoft.com/dotnet/api/system.threading.tasks.valuetask-1.configureawait?view=net-11.0).
Those types and the [async disposal and enumeration extensions](https://learn.microsoft.com/dotnet/api/system.threading.tasks.taskasyncenumerableextensions.configureawait?view=net-11.0)
use the Boolean overload. Turning a value task into a task just to change
the spelling could introduce allocations.

## Faults and context

On both runtimes, the Boolean overload maps `false` to
`ConfigureAwaitOptions.None`. The enum overload first checks the option bits.
Both construct the same configured awaitable for these arguments.
See the .NET 10 sources for
[`Task`](https://github.com/dotnet/runtime/blob/v10.0.8/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task.cs#L2451-L2471)
and [`Task<TResult>`](https://github.com/dotnet/runtime/blob/v10.0.8/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Future.cs#L513-L537)
and the .NET 11 sources for
[`Task`](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task.cs#L2605-L2625)
and [`Task<TResult>`](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task_T.cs#L513-L537).

The 20 non-generic calls perform navigation, conversion, serialization or
transport flushes. Suppressing faults on those paths could turn an incomplete
operation into an apparent success. No call opted into `SuppressThrowing`
or `ForceYielding`. A generic task would also reject suppression because a
failed operation has no result. See [CA2261](https://learn.microsoft.com/dotnet/fundamentals/code-analysis/quality-rules/ca2261).

Four of the 440 [route anchors](../../../../tests/System.Text.Xml.WarningConsumers/README.md)
now require `None`. The mutation tests reject a reader that recaptures the
context and a writer that suppresses failed or canceled flushes. The
`.editorconfig` relaxations for MA0004 and CA2007 in the issue apply to
test and harness paths. Product code retains the configured analyzer
rules, `latest-recommended` and warnings as errors.

## Emitted code

The [metadata comparison](lowering.csv) opens each authentic DLL with
`PEReader`. Every Debug and Release pair preserved the same method census
and async markers. The final two columns count distinct references to
the two overloads, which several call sites can share.

| Target | Assembly | Runtime async flags | Async state-machine attributes | Async iterators | Boolean refs before → after | Options refs before → after |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| .NET 10 | System.Text.Xml | 0 | 128 | 0 | 7 → 0 | 0 → 7 |
| .NET 10 | System.Net.Http.Xml | 0 | 12 | 2 | 5 → 0 | 0 → 5 |
| .NET 10 | System.Text.Xml.AspNetCore | 0 | 6 | 0 | 1 → 0 | 0 → 1 |
| .NET 10 | System.Text.Xml.Json | 0 | 3 | 0 | 1 → 0 | 0 → 1 |
| .NET 11 | System.Text.Xml | 128 | 0 | 0 | 7 → 0 | 0 → 7 |
| .NET 11 | System.Net.Http.Xml | 12 | 0 | 2 | 5 → 0 | 0 → 5 |
| .NET 11 | System.Text.Xml.AspNetCore | 6 | 0 | 0 | 1 → 0 | 0 → 1 |
| .NET 11 | System.Text.Xml.Compression | 0 | 8 | 0 | 1 → 0 | 0 → 1 |

The .NET 11 compression project retains compiler state machines for
[its pooled builders](../../p10/pipes/README.md). This preserves the
existing exception to runtime async. Each of the [eight benchmark DLLs](children.csv)
also passed a separate overload and async metadata check. The verifier
matches each file to the core digest reported by its child process.

The [test reports](verification/tests.csv) cover 20,420 executions in
Release and 20,442 in Debug. Both solutions built separately in each
configuration with zero errors and warnings. The [other gates](verification/checks.csv)
include the [dependency checks](verification/dependencies.csv), package
and deployment probes, warning consumers and
[wire checks](verification/metadata.csv). See [the scope and limits of
validation](../verification/README.md).

## Async benchmark results

We compared `455eb8b` and `2d8eb59` twice in opposite orders on each runtime.
Each round had 18 library cases and two native controls. See
[the 160 observations](trials.csv), [40 paired comparisons](pairs.csv)
and [iteration data](data). For each case, we took the median of two byte
counts per build and the median of the two within-round rate changes.
The summary gives equal weight to each library case.

| Runtime | Same median B/op | Range of changes in B/op | Cases passing timing screen | Median rate change in passing cases |
| --- | ---: | ---: | ---: | ---: |
| .NET 10.0.8 | 17/18 | 0 to +1 | 0/18 | Inconclusive |
| .NET 11.0.1 | 12/18 | −16.5 to +17.5 | 18/18 | +2.25% |

All 24 measurements per launch remain in the data. We required a coefficient
of variation at or below 5% in all four launches for each case.
The .NET 11 changes ranged from +0.58% to +5.31%, with 12 cases faster
in both rounds. The native read and write controls also moved by +2.79%
and +4.42%. **These observations do not establish a benefit from the
overload change.**

### Every difference in library allocations

| Runtime | Workload | Boolean B/op | Options B/op | Change |
| --- | --- | ---: | ---: | ---: |
| 10 | Suspended public token write | 19,656 | 19,657 | +1 |
| 11 | Deferred scalar read | 19,056 | 19,055.5 | −0.5 |
| 11 | Suspended flat write, generated default | 1,915.5 | 1,918.5 | +3 |
| 11 | Suspended flat write, generated metadata | 1,908 | 1,918.5 | +10.5 |
| 11 | Suspended flat write, reflection | 1,919.5 | 1,903 | −16.5 |
| 11 | Suspended public token read | 165,426.5 | 165,444 | +17.5 |
| 11 | Suspended public token write | 19,815 | 19,818.5 | +3.5 |

The .NET 11 generated metadata writes measured 1,897 and 1,919 B/op
on the Boolean build, and 1,918 and 1,919 B/op on the updated build.
The native .NET 11 read and write medians rose 14.5 and 14 B/op.
The .NET 10 native read rose 364 B/op. The experiment does not resolve
a per-operation allocation this small reliably across suspensions.
Strict allocation equality remains unproven.

### Why the .NET 10 timings are inconclusive

Of 80 .NET 10 launches including controls, 73 exceeded 5% variation.
In 35, the last four actual iterations had a median time more than
25% below the first four. In the first Boolean generated flat write,
the same 49,632 operations took about 192 ms at the start of the
measured iterations and 67 ms at the end. This happened after 24
warmups. At the workload level the median rate change across the 18
library cases shifted from −2.99% in one order to +8.06% in the other.
The earlier [P7/P12 study](../../p7-p12/README.md) also found high
variation on .NET 10. Selecting only the last few iterations would
change the job after collecting the measurements.

### Did tiering continue during measurement?

Yes on these .NET 10 launches. We traced the retained benchmark DLLs in
separate processes so the tracing work cannot affect the rows above.
The [EventPipe results](../tiers/task) cover four cases per build with
tiering enabled and two per build with it disabled. The
[576 intervals](../tiers/task.csv) distinguish events inside an iteration
from events in the preceding gap.

| Measured workload windows | Windows | Optimized Tier 1 loads in process | In System.Text.Xml | Thread pool adjustments |
| --- | ---: | ---: | ---: | ---: |
| Eight tiered launches | 192 | 2,281 | 279 | 81 |
| Four single-tier launches | 96 | 0 | 0 | 27 |

The counts exclude inter-iteration gaps and warmups. Each of the 279
serializer events identified the same module and method at an earlier,
different known tier in that process. In the Boolean deferred read,
actual iterations 18, 19 and 20 took 237.7, 294.5 and 127.7 ms for the
same 6,768 operations. During iteration 19, 385 optimized loads included
85 in the serializer. Thread pool updates also occurred in iterations
19 and 20. The traces establish that optimization continued during
measurement. They cannot apportion the timing change between JIT work,
execution of faster code and scheduling. This study uses conventional
async lowering. See the [separate .NET 11 study](../micro/README.md)
for runtime async.

### Same generated jobs with tiering disabled

We repeated the two orders without tracing and with tiered compilation
disabled for the whole process. The probe reused the four .NET 10 jobs
including all 20 cases in each one. The raw [measurements](../tiers/fixed)
and [comparison](../tiers/fixed-pairs.csv) report the bytes recorded
by the GC divided by the operation count before rounding to whole bytes.

Of 80 launches, 14 exceeded 5% variation, down from 73 in the tiered
comparison. **All 18 library cases matched at whole-byte precision**.
The largest absolute difference between the two medians was 0.028 B/op.
Twelve library cases passed the timing screen with a median paired rate
change of +0.008%. All six cases that missed the screen involved suspended
flat writes or flushes. The two native controls ran 1.91% and 2.54% faster.
This narrows the source of the noise. Single-tier execution and a console
host differ from the original job, and there are only two rounds.
Strict performance parity on the tiered runtime remains unresolved.

### What changed after 96 warmups?

We repeated all 20 cases on .NET 10.0.8 and 11.0.1 for both versions
of the Task calls. The [160 additional measurements](extended/trials.csv)
use the same 24 timed iterations, target duration, CPU, fixtures and
launch order. We kept every observation. Each case has two pairs,
one in each order. The original and extended experiments ran at
different times.

The table counts a launch as noisy when its sample coefficient of
variation exceeded 5%. For the rate comparison we include a library
case only if all four launches passed the screen. The rate column
shows the median across eligible cases of their paired percentage
changes in documents/s, comparing `None` with `false`. Allocation
counts compare the median B/op of the two runs for each library
case, regardless of timing variation. The noisy launch counts and median
variation include both native controls. The other columns cover library cases.

| Runtime | Warmups | Noisy launches | Median variation | Eligible library cases | Rate change | Equal B/op |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 10.0.8 | 24 | 73/80 | 16.63% | 0/18 | — | 17/18 |
| 10.0.8 | 96 | 27/80 | 2.22% | 8/18 | +0.38% | 17/18 |
| 11.0.1 | 24 | 0/80 | 1.57% | 18/18 | +2.25% | 12/18 |
| 11.0.1 | 96 | 18/80 | 1.01% | 11/18 | −0.72% | 13/18 |

On .NET 11 the median variation improved while more launches crossed
the cutoff. The eligible workloads changed. In the extended
[comparison](extended/pairs.csv), four of the eleven eligible .NET 11
cases were slower in both orders. The generated flat writes changed by
−2.94% with the default context and −3.82% with metadata, with 1,056
B/op throughout. Public token reads and writes changed by −3.28% and
−2.94%. The corresponding native control rates changed by −3.25% and
−2.19%. The generated default suspended write changed by −7.19%, with
three of four launches above the variation threshold. See the [paired
original and extended data](extended/moves.csv) for the full ranges.

Allocation differences across the 18 library cases ranged from −0.5
to 0 B/op on .NET 10 and from −12 to +12 B/op on .NET 11 after 96
warmups. The .NET 10 native token read demonstrates why even an
unchanged control can move the median. On the same Boolean revision
the two extended launches reported 408,529 and 444,954 B/op. They
used identical host, serializer, generated launcher and engine
digests and 400 operations per iteration. The public reader reported
165,328 B/op in both. This also puts the 37,225 B/op increase for that
native control in the [latest full sweep](../stream/serializer/changes.csv)
in context. These observations cannot attribute the native difference
to a project change.

#### Code loading in the extended runs

The [16 extra traces](extended/events.csv) cover four cases, with 96
warmup and 24 measured intervals in each launch. Of 1,920 intervals,
384 were measurement intervals. These traced launches are excluded from
the timing comparison. We counted 258 optimized Tier 1 loads during
measurement on .NET 10, of which 220 occurred in the native token
read. We counted 18 on .NET 11. Neither runtime showed optimized
Tier 1 loads in `System.Text.Xml` during those measurements. Worker
adjustments and code loads outside the serializer still occurred.
These four cases cannot establish that every method reached steady
state.

The [binary checks](extended/images.csv) cover the serializer and
benchmark host in 16 short and long pairs. The .NET 11 files matched
byte for byte. On .NET 10 the initial file hash check failed. The
BenchmarkDotNet job names changed from `GPEMZI` to `NGITTS` in the
embedded debug paths. [Method IL and the remaining bytes matched](../method.md#longer-jit-warmup)
after accounting for the six identified build and debug fields.
Generated launchers encode the changed job and have separate receipts.

Longer warmup improved the .NET 10 timing stability on this machine.
The different signs on .NET 11, changes in controls and remaining
variation prevent a claim of zero throughput or allocation regression.
The [runtime async comparison](../micro/README.md#runtime-async-and-jit-activity)
varies the compiler configuration separately.

### Did the optimized serializer code change?

For the three changed methods that produced separate listings in this
preflight, **the disassembly text matched exactly within each runtime**.
We ran the [eight measured host and serializer pairs](code/runs.csv)
again in fresh processes, with tiering disabled and JIT diagnostics on.
These checks did not contribute to the timing results. Each host passed
all 63 fixture and carrier checks, including the ten async and suspended
checks.

The table shows the JIT's reported code sizes in bytes. The [method
list](code/methods.csv) includes each signature and listing digest.
On .NET 10 each method produced an entry and a compiler state machine's
`MoveNext`. On .NET 11 the JIT marked one listing per method as async.
Two methods also had a separate entry with a task or value task result.

| Method | .NET 10 entry | .NET 10 MoveNext | .NET 11 entry | .NET 11 async |
| --- | ---: | ---: | ---: | ---: |
| `WriteFlatRootAsync` | 114 | 11,149 | 485 | 7,125 |
| `ReadAsyncScalar` | 114 | 2,728 | — | 2,468 |
| `Utf8XmlStreamWriter.AwaitFlushAsync` | 107 | 655 | 533 | 492 |

The files for [10.0.8](code/net10.json) and [11.0.1](code/net11.json)
retain every line, including comments and whitespace, once per runtime.
Each file reproduces the four corresponding raw listing hashes across
two launches per revision. All 44 method listings were complete.
The JIT's diffable output omits address differences. This is a comparison
of printed text. It cannot establish native image identity, identical
tiered code, or that each changed branch ran. For example, the fallback
stream flush in `WriteFlatRootAsync` can be present even on a run that
took another path. Fourteen other changed serializer methods had no
standalone listing in these checks. See the [capture method](../method.md#optimized-serializer-listings)
and [per-launch receipts](code/receipts).

### Which streaming cases exercised these calls?

In [separate diagnostic launches](coverage/README.md), four scalar
reads and three deferred flushes reached a changed Task call on CPU 2.
Across those seven cases on both runtimes and both warmup settings,
27 of 28 comparisons had equal median B/op. One fell by 0.5 B/op.
All measured increases occurred in cases where the diagnostic recorded
no visit. This narrows the allocation question. The timing uncertainty
remains. On four CPUs some flushes completed before the writer needed
the Task overload.

### HTTP, ASP.NET Core and CoreWCF

The [six host builds](http/receipts.json) cover the historical and updated
contracts, both runtimes and the .NET 11 compiler controls. The final
[54 sessions](http/trials.csv) measured 1,071,144 requests. We verified all
684 host, case and serializer pairs against the same contracts at
`455eb8b`. The [full results](http/medians.csv) include native controls
alongside each library mode. See [the individual changes](http/paired.csv),
[the group comparisons](http/paired-summary.csv) and
[latency and collections](http/latency.md).

The table compares the updated workloads immediately before and after
the Task change. Entries show **change in managed B/request and change
in requests/s**. Each is the geometric mean of the ratios of three-trial
medians, minus one. MVC includes the 15 healthcare MVC workloads as
well as the ten general ones. The FHIR HTTP client accounts for the
remaining case in the 38-case comparison.

| Runtime | Serializer | Scope | Change in B/request | Change in rate |
| --- | --- | --- | ---: | ---: |
| 10.0.8 | Native | All 38 | +0.08% | +2.09% |
| 10.0.8 | Reflection | All 38 | −0.03% | +2.25% |
| 10.0.8 | Source generation | All 38 | −0.06% | +3.12% |
| 10.0.8 | Source generation | 25 MVC | +0.08% | +2.85% |
| 10.0.8 | Source generation | 12 SOAP | −0.37% | +4.00% |
| 11.0.1 | Native | All 38 | +0.07% | +0.86% |
| 11.0.1 | Reflection | All 38 | +0.14% | −1.92% |
| 11.0.1 | Source generation | All 38 | +0.04% | +0.17% |
| 11.0.1 | Source generation | 25 MVC | −0.03% | −1.73% |
| 11.0.1 | Source generation | 12 SOAP | +0.18% | +4.38% |

All six hosts were built separately for each commit. Transport,
serialization, scheduling and the client all contribute to these
measurements. Some of the native controls moved more than the corresponding
library results. The comparison checks end-to-end impact and cannot
isolate the cost of a specific await. Use the [method](../method.md)
to repeat either experiment.
