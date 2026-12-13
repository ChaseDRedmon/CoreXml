# Streaming UTF-8 number allocations

[Issue #663](https://github.com/ChaseDRedmon/System.Text.Xml/issues/663) came
from a [repeat of the P7/P12 comparison](../balanced/README.md). Large
order POSTs were slower in all four rounds. A separate experiment found
that numeric element text became a temporary string, even when its entire
UTF-8 value was already available. That allocation was present on earlier
versions too. The experiment does not establish the cause of every timing
difference.

On the 7,500-line order, removing that work saved **419,824 bytes per read**
for reflection and source generation on both runtimes. This is about
410 KiB, or 17.0% of the managed bytes used in the direct read. The result
object, its lines, lists and string-valued members still allocate. Actual
HTTP requests also include the client, server and serialized reply.

[Direct trial data](trials.csv) · [GC and rate ranges](summary.csv) ·
[Allocation traces](samples.csv) · [HTTP changes](http/paired.csv) ·
[Full serializer comparison](serializer/changes.csv) ·
[Reproduction](../method.md#streaming-numeric-elements)

## From a sample to a byte count

In [the first observation](baseline.csv), 257 eight-digit Int32 values
allocated exactly 4,112 bytes more than 257 one-digit Int32 values on
each runtime. Both tests return a list with the same count and element
type. The difference is 16 bytes per element. In the independent .NET 11
GC trace for the longer input, the 893 string samples attributed to this
handler had object size 40 B. The Decimal input had 732 samples at 32 B.
The string control had 729 at 32 B. The call path was

```text
Utf8XmlReader.GetString
XmlSerializer.StreamingDeserializer.HandleTextToken
XmlSerializer.StreamingDeserializer.ProcessToken
XmlSerializer.ProcessStreamingBuffer
XmlSerializer.DeserializeFromPipeCoreAsync
```

The streaming reader previously decoded a complete value to UTF-16,
then parsed the number at the end tag. The new
[scalar path](../../../../src/System.Text.Xml/Text/Scalar.cs) attempts a
direct parse from at most 128 unescaped UTF-8 bytes in one complete
token. It uses the runtime's [Int32](https://learn.microsoft.com/dotnet/api/system.int32.tryparse?view=net-11.0),
[Int64](https://learn.microsoft.com/dotnet/api/system.int64.tryparse?view=net-11.0)
and [Decimal](https://learn.microsoft.com/dotnet/api/system.decimal.tryparse?view=net-11.0)
span overloads with the same invariant styles as the string path.
It still boxes the result. The [frame](../../../../src/System.Text.Xml/XmlSerializer.AsyncStreamRead.Frames.cs)
retains a successful value only until the matching end tag. Failed
conversions keep the previous conversion and exception ordering.
A malformed end tag still takes precedence.

When the close tag starts in the current segment, the
[lookahead](../../../../src/System.Text.Xml/XmlSerializer.AsyncStreamRead.Text.cs)
can now check the next two bytes without constructing another sequence
cursor. It preserves the fallback for a split close tag and leaves
validation and quota accounting with the reader. This affects strings too.

## Same host, different serializer

The [collector](collect.py) compiles [a direct probe](Probe/Program.cs)
against the updated-input host at `2d8eb59`. For each runtime the
second copy differs by exactly one DLL, the serializer at `42e0f4a`.
It uses workstation GC with a 128 MiB heap limit, one reported processor,
affinity to CPU 2, tiering disabled and ReadyToRun enabled. For each
runtime we reversed the order twice and kept all four pairs. The tables
give median bytes per operation and median within-pair changes in
operations per second. All 72 direct rate comparisons were positive.
Both optimizations ran together. The string result also benefited from
the faster lookahead, so these timings cannot isolate either change.

| Input | Managed B/read before → after | Saved B/read | .NET 10 rate | .NET 11 rate |
| --- | ---: | ---: | ---: | ---: |
| Int32, `1` | 16,752 → 10,584 | 6,168 | +39.60% | +40.75% |
| Int32, `12345678` | 20,864 → 10,584 | 10,280 | +43.23% | +43.89% |
| Int64, `-5432109876` | 27,000 → 14,664 | 12,336 | +34.97% | +41.28% |
| Decimal, `10.25` | 33,104 → 24,880 | 8,224 | +24.15% | +34.97% |
| String, `10.25` | 16,720 → 16,720 | 0 | +20.25% | +11.59% |
| 256 lines, generated | 84,544 → 70,128 | 14,416 | +15.73% | +16.07% |
| 256 lines, reflection | 84,544 → 70,128 | 14,416 | +13.75% | +12.27% |
| 7,500 lines, generated | 2,471,768 → 2,051,944 | 419,824 | +15.91% | +16.38% |
| 7,500 lines, reflection | 2,471,768 → 2,051,944 | 419,824 | +13.01% | +14.47% |

Each scalar case contains 257 unwrapped values in a segmented batch,
with the split after the root start tag. Its 2,048 measured reads have
the individual tokens in one segment. The [order fixtures](../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/Models.cs)
use 4 KiB segments with 38,495 or 1,131,596 bytes of XML. The smaller
case uses 768 reads, the larger 32. Each case warms up separately
before collection. A measured read includes creation and completion
of a fresh pipe. It must complete synchronously on the same managed
thread for the per-thread byte count to apply. The probe checks the
model before and after measurement, including byte-for-byte order
round trips. These are in-memory limits. A pipe that suspends or splits
more tokens can behave differently.

### Separate allocation traces

On .NET 11 each trace covers 8,192 measured reads along with process
startup and 1,025 other reads for warmup and validation. GC allocation ticks sample objects.
They supply stacks and object sizes. The untraced byte counters above
supply the per-operation totals.

| Input | String samples at the handler before → after | Bytes saved per scalar |
| --- | ---: | ---: |
| Int32, eight digits | 887 → 0 | 40 |
| Decimal | 722 → 0 | 32 |
| String | 735 → 711 | 0 |

No trace reported lost events. The [verifier](probe.py) checks the [archive](observations.json)
against assembly identities, operation counts and the XML input digests.
It checks the trace event counts and reconstructs the serialized ticks
in their original order. The earlier 893, 732 and 729 samples came from
the original baseline trace sessions. They are separate from these six
paired traces.

## Through ASP.NET Core

The [HTTP runs](http/trials.csv) include 54 fresh suite processes
across two runtimes, the earlier and updated workloads, and two
additional .NET 11 runtime async configurations. Each ran three times.
Those 2,052 rows cover 1,071,144 measured requests. The counts exclude
warmups and verification. We also checked [loaded assemblies](http/loaded.csv)
separately. Here are the medians for generated MVC order POSTs on the
updated workloads relative to the same workloads on [#662](https://github.com/ChaseDRedmon/System.Text.Xml/pull/662).
The measured process contains both the client and server.

| Runtime | Order | Managed B/request before → after | Bytes | Requests/s before → after | Rate | p95 ms before → after |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| .NET 10 | 10 lines | 8,987 → 8,987 | 0.00% | 14,504.4 → 15,166.1 | +4.56% | 0.084 → 0.081 |
| .NET 10 | 256 lines | 91,751 → 77,321 | −15.73% | 2,121.8 → 2,333.8 | +9.99% | 0.561 → 0.505 |
| .NET 10 | 1 MiB | 2,498,918 → 2,079,675 | −16.78% | 99.4 → 111.6 | +12.27% | 11.098 → 9.909 |
| .NET 10 | 10 MiB | 25,708,218 → 21,510,488 | −16.33% | 8.5 → 9.6 | +12.94% | 127.304 → 109.992 |
| .NET 11 | 10 lines | 8,715 → 8,722 | +0.08% | 14,817.8 → 14,301.4 | −3.49% | 0.085 → 0.091 |
| .NET 11 | 256 lines | 91,346 → 76,923 | −15.79% | 2,164.8 → 2,293.7 | +5.95% | 0.548 → 0.535 |
| .NET 11 | 1 MiB | 2,491,875 → 2,073,478 | −16.79% | 96.9 → 105.9 | +9.29% | 11.513 → 10.366 |
| .NET 11 | 10 MiB | 25,631,680 → 21,438,731 | −16.36% | 8.2 → 9.5 | +15.85% | 129.938 → 111.605 |

The 1 MiB and 10 MiB names refer to the benchmark fixtures. They send
1,131,596 and 11,389,097 bytes. Each 10 MiB trial measures only five
requests. Reflection also used 16.3–16.8% fewer bytes on those two
sizes. On .NET 11 the native controls changed by less than 0.004% in
managed bytes. The small order shows no comparable saving. These are
medians of process-wide counters. They include HTTP buffers and activity
from other threads. See [ranges](http/medians.csv) before extrapolating
a single rate or collection count.

Across all 38 generated workloads on .NET 11 the geometric mean of the
allocation ratios fell 1.41% relative to #662. Fourteen used fewer bytes,
22 used more and two were unchanged. The rate rose 1.79% with 18 slower
rows. Even native XML rose 1.72% on the same aggregation. For the 12
SOAP rows alone, the changes were −0.05% in bytes and −0.09% in rate.
These controls limit what the aggregate can say about the direct
optimization. [Details by scope](http/paired-summary.csv)

The [SOAP 1.1 driver](../../../../benchmarks/System.Text.Xml.IntegrationBenchmarks/CoreWcfBenchmarks.cs)
checks WCF `ChannelFactory` clients on flat and ten-line orders for all
three modes in verification. The timed calls use `HttpClient` to send
prepared SOAP requests and drain the responses. This measures the service
and HTTP round trip. It excludes the cost of constructing client proxies
or materializing typed replies in those proxies.

The .NET 11 generated ITI-38 SOAP 1.2 query with 50 results varied from
486.8 to 1,281.5 requests/s. Its median was 713.7 versus 1,173.0 for
native XML, with 21,525 versus 35,050 managed B/request. It was the only
one of the 38 generated .NET 11 rows slower than native XML. A separate
[warmup investigation](iti38/README.md) keeps that observation in place.

## Reversing the launch order

We repeated the comparison to the P7/P12 application after applying
the streaming change. This time we used the **original** workload
definitions on both applications, including the older healthcare input.
Each ran first twice per runtime. This adds 48 suite processes and
952,128 measured requests, separate from the preceding results. The
[run order](repeat/sessions.json), [trials](repeat/trials.csv) and
[medians](repeat/medians.csv) record all four rounds.

Each percentage below is the geometric mean of the 38 ratios of
per-workload medians, expressed as a change. The final columns count
workloads where the later build used more bytes or had a lower rate
in every round. Ties count in neither column.

| Runtime | Serializer | B/request | Requests/s | More bytes 4/4 | Slower 4/4 |
| --- | --- | ---: | ---: | ---: | ---: |
| .NET 10.0.8 | Native | +0.02% | −1.03% | 2 | 3 |
| .NET 10.0.8 | Reflection | −7.36% | +2.93% | 1 | 6 |
| .NET 10.0.8 | Generated | −2.91% | −0.99% | 3 | 1 |
| .NET 11.0.1 | Native | −0.04% | −1.75% | 0 | 2 |
| .NET 11.0.1 | Reflection | −8.46% | −3.03% | 3 | 5 |
| .NET 11.0.1 | Generated | −1.97% | −1.59% | 3 | 6 |

These generated MVC comparisons use the **median of four within-round
changes**. The third column uses the [earlier repeat](../balanced/changes.csv)
up to the Task change. The remaining columns use the
[new repeat](repeat/changes.csv) through streaming reads. Both compare
to their own P7/P12 control. The last column reports the number of rounds
the new build ran faster than that control.

| Runtime | Order | Earlier rate | Latest rate | Latest B/request | Latest p95 | Faster |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| .NET 10.0.8 | 256 lines | −3.21% | +1.16% | −19.16% | −10.35% | 3/4 |
| .NET 10.0.8 | 1 MiB | −6.92% | +2.68% | −16.92% | −2.94% | 3/4 |
| .NET 10.0.8 | 10 MiB | −6.07% | +8.25% | −16.35% | −8.77% | 4/4 |
| .NET 11.0.1 | 256 lines | −10.27% | −1.35% | −19.26% | +6.18% | 0/4 |
| .NET 11.0.1 | 1 MiB | −10.98% | −2.50% | −16.94% | +3.58% | 1/4 |
| .NET 11.0.1 | 10 MiB | −9.14% | +3.88% | −16.41% | −7.36% | 4/4 |

The generated order POSTs above used less memory in all 24 comparisons.
The 10 MiB POST also ran faster every time. The latest .NET 11 rate
for 256 lines remained below P7/P12 in all four rounds. The larger
1 MiB case was slower in three rounds. Those costs are easy to miss
when comparing only with the immediately preceding revision.

The generated 1 MiB .NET 11 SOAP 1.1 order used 2.44% fewer bytes
but ran 8.02% slower by the median paired change. The generated
Carequality XUA queries for ITI-38 and ITI-55 used more memory in
every round on both runtimes. On .NET 11 those increases were 2.98%
and 2.07%. The TEFCA ITI-39 SOAP response also showed higher figures
in all four .NET 11 rounds, though the change was only 0.007%.
These are whole applications with different dependency versions.
The [adapter study](../swap/README.md) addresses a narrower question.

The [summary by protocol](repeat/summary.csv) includes all four
individual rounds. The [method](../method.md#reversing-the-p7p12-and-task-host-order)
explains how the collector verifies the old binaries. For the overall
impact on the serializer, the [separate comparison](serializer/changes.csv)
spans the combined milestone build through the streaming reader,
including the Task await change.
