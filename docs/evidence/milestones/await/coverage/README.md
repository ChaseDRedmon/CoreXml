# Which streaming benchmarks reach a changed Task call?

Seven of the 18 library cases reached a Task call changed by
[#662](https://github.com/ChaseDRedmon/System.Text.Xml/pull/662) in the
single-CPU diagnostic. **None of those seven showed an increase in median
bytes per operation** in either of the paired benchmark series. Of the
28 comparisons across two runtimes and two warmup counts, 27 were equal.
The .NET 11 deferred scalar read changed from 19,056 to 19,055.5 B/op
with 24 warmups. This difference is below the resolution we can reliably
attribute to a source change.

The [measurements](cases.csv) join the untimed call counts with the
original [24-warmup](../pairs.csv) and [96-warmup](../extended/pairs.csv)
series. Each rate is the median paired change across the eligible cases
in that row. Eligibility requires at most 5% sample variation in all
four launches. All allocation comparisons use both launches of each arm.

| Runtime | Warmups | Equal median B/op | Cases passing the timing screen | Median change in documents/s |
| --- | ---: | ---: | ---: | ---: |
| 10.0.8 | 24 | 7/7 | 0/7 | — |
| 10.0.8 | 96 | 7/7 | 2/7 | +1.00% |
| 11.0.1 | 24 | 6/7 | 7/7 | +2.72% |
| 11.0.1 | 96 | 7/7 | 4/7 | −0.47% |

The other 11 library cases and the two native controls had no visits
to the modified Task calls on either CPU mask. That includes all the
library cases with positive allocation differences in either series.
For example, the .NET 11 suspended public token read moved by +17.5
B/op in one experiment and −10.5 B/op in the other. Counting the calls
helps narrow the explanation. It cannot determine which objects caused
the variation, exclude changes in JIT decisions or prove throughput
parity. The [complete results](../README.md#async-benchmark-results)
retain all 18 library cases.

## How the writer can bypass a call

The four scalar reads each reached [GetValueAsync](https://github.com/ChaseDRedmon/System.Text.Xml/blob/2d8eb59cc187990a8738171961dec2440981c214/src/System.Text.Xml/XmlSerializer.AsyncRead.cs#L91)
once per operation. Every returned Task was complete at observation.
A stream can suspend while reading the input and still produce an already
available scalar value.

The other three cases use a separate flush after a deferred write with
the default generated, metadata-only generated and reflection contracts.
The [test stream](https://github.com/ChaseDRedmon/System.Text.Xml/blob/2d8eb59cc187990a8738171961dec2440981c214/benchmarks/System.Text.Xml.Benchmarks/DeferredFlushBenchmarks.cs#L44-L71)
signals a request before returning its flush task. The controller can
release it while the [writer](https://github.com/ChaseDRedmon/System.Text.Xml/blob/2d8eb59cc187990a8738171961dec2440981c214/src/System.Text.Xml/Writers/Utf8XmlStreamWriter.cs#L429-L436)
is checking for synchronous completion. A completed successful flush
takes the fast path. Otherwise the writer enters
[AwaitFlushAsync](https://github.com/ChaseDRedmon/System.Text.Xml/blob/2d8eb59cc187990a8738171961dec2440981c214/src/System.Text.Xml/Writers/Utf8XmlStreamWriter.cs#L468-L482).
The task can complete between the two checks.

| Runtime | CPU IDs | Incomplete at changed call | Complete at changed call | Bypassed call |
| --- | --- | ---: | ---: | ---: |
| 10.0.8 | 2 | 3,072 | 0 | 0 |
| 11.0.1 | 2 | 3,072 | 0 | 0 |
| 10.0.8 | 2–5 | 3,071 | 0 | 1 |
| 11.0.1 | 2–5 | 3,010 | 3 | 59 |

Each row covers three cases, two revisions, two launches per revision
and 256 invocations per case. Only the CPU 2 runs match the affinity of
the benchmark jobs. The additional four-CPU launches illustrate that the
schedule matters. The [IsCompleted](https://learn.microsoft.com/dotnet/api/system.threading.tasks.task.iscompleted?view=net-11.0)
observation is a snapshot before `ConfigureAwait`. It does not establish
that the await suspended. None of these counts came from timed processes.

## Evidence and limits

The [collector](collect.py) wraps each of the 25 Task receivers in eight
serializer source files in a disposable build of each revision. It uses
the existing [Boolean](../bindings/base.csv) and [options](../bindings/new.csv)
compiler classifications. The other 33 changed calls are in other projects.
The [counter](TaskSites.cs) passes the same task with its original static
type to the original overload. We checked the [compiler output](metadata.csv)
for both targets and compared the flags and overload references with
the [original child assemblies](../children.csv).

Each of eight retained benchmark host directories supplied an unmodified
control and a copy with the instrumented serializer. We ran both on the
two CPU masks. In each launch the [driver](Exercise.cs) checks 20 cases
across 19 benchmark methods. The scalar read runs with one and 2,000
repetitions. The driver sets up the fixture before sampling and
validates wire bytes, text or the token sequence after each call.
The 32 processes completed 163,840 invocations, half with counters.
The reflection driver and counter can change scheduling. The performance
numbers come exclusively from the earlier BenchmarkDotNet processes.

An initial unrestricted diagnostic stopped on the first .NET 11
instrumented launch. It incorrectly required the same path on every
invocation. We excluded that attempt. The final [per-call data](visits.json)
record `-1` for no changed call. Otherwise, twice the zero-based site
index gives the slot for a complete task. Add one for an incomplete task.
The only positive slots observed were 38 and 39 for the flush and 40 for
the scalar read. Additional calls in a single invocation fail the check.

The [verifier](verify.py) checks the source transformations, rebuilds
the 32 launch logs from the saved results and original fixture lines,
checks them against the [receipts](receipts) and recalculates the
[case table](cases.csv). See [how to repeat the diagnostic](../../method.md#task-call-counts).
