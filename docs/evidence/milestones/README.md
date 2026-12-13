# XML benchmarks across the milestone changes

A generated .NET 11 MVC request with a 7,500-line order allocated
**2,073,478 bytes** on the latest build, down from **2,491,875 bytes**
just before the streaming reader change. The corresponding 10 MiB POST
saved **4,192,949 bytes**. The ten-line order showed no such saving.
All three include the Kestrel server, client, XML response and draining
the body. [How we traced the difference](stream/README.md)

[Project results](../../../README.md#measured-performance) ·
[Changes by workload](pipelines/history.md) ·
[Allocations, latency and GC](stream/http/latency.md) ·
[Serializer results](micro/README.md) ·
[Issues and pull requests](coverage.md) ·
[Reproduction](method.md)

## How much changed on the same requests?

We kept the original ASP.NET Core, CoreWCF and healthcare fixtures
through all the revisions in this table. Each row compares **the same
final build** at `42e0f4a` with a different reference. The table shows
source generation across 38 workloads. For each metric we took the
median of three runs per workload at each new revision, then the geometric
mean of the 38 ratios. P9 is the single historical .NET 10 run from the
earlier README. Each workload counts once, regardless of request volume.
Lower bytes and higher throughput are improvements.

| Runtime | Reference | Change in managed B/request | Change in requests/s | Fewer bytes | Faster |
| --- | --- | ---: | ---: | ---: | ---: |
| .NET 11.0.1 | Before #584 | −19.66% | +5.29% | 32/38 | 23/38 |
| .NET 11.0.1 | Through #587 | −2.53% | +1.00% | 30/38 | 19/38 |
| .NET 11.0.1 | After P7/P12 | −2.04% | −3.58% | 31/38 | 11/38 |
| .NET 10.0.8 | Previous README (P9) | −23.81% | +18.01% | 31/38 | 27/38 |
| .NET 10.0.8 | Before #584 | −18.29% | +7.07% | 30/38 | 28/38 |
| .NET 10.0.8 | Through #587 | −0.84% | +2.40% | 26/38 | 22/38 |
| .NET 10.0.8 | After P7/P12 | −0.88% | +0.35% | 30/38 | 19/38 |

The .NET 11 comparison with P7/P12 illustrates the tradeoff. Managed
allocation fell in 31 cases while throughput fell in 27. Runs at
different times include host variation. We also [varied the order](stream/README.md#reversing-the-launch-order)
of the P7/P12 and latest applications across four rounds per runtime. Use the
[full results](stream/http/summary.csv) for the native and reflection
controls, the [history](pipelines/history.md) for individual workloads,
and the [P7/P12 archive](../p7-p12/README.md) for the earlier comparisons.

## How did the updated inputs perform?

The [main table](../../../README.md#kestrel-aspnet-core-and-corewcf-soap)
uses the updated healthcare inputs. Several [messages changed size](pipelines/sizes.md).
On those inputs, generated serialization used fewer managed bytes than
native XML on all 38 workloads on each runtime. The geometric means
were 60.33% fewer bytes on .NET 11 and 57.81% fewer on .NET 10. The
corresponding rate ratios were 3.10× and 3.27×. One .NET 11 generated
SOAP query was slower than native XML. See the [ITI-38 trials and warmup check](stream/iti38/README.md).

| .NET 11 generated workload | Requests/s | Managed B/request | p95 ms |
| --- | ---: | ---: | ---: |
| MVC, 1 MiB order GET | 759.1 | 18,082 | 1.67 |
| MVC, 1 MiB order POST | 105.9 | 2,073,478 | 10.37 |
| SOAP 1.1, 1 MiB order | 82.5 | 9,984,296 | 14.27 |
| Carequality SOAP 1.2 with XUA, ITI-55 | 3,341.5 | 54,705 | 0.35 |
| TEFCA SOAP 1.2, ITI-39 at 250 kB | 2,275.2 | 544,991 | 0.55 |
| FHIR, 5,000-entry directory GET | 76.5 | 133,093 | 14.94 |
| FHIR, 5,000-entry directory POST | 6.7 | 39,173,692 | 172.61 |

The FHIR POST builds a directory in memory. An earlier [live-object
study](directory-read/README.md) on `2d8eb59` found 38,638,768 bytes
of heap growth with that deserialized model held alive. Releasing
temporary buffers alone cannot eliminate the cost of retaining the
model. The GET writes an existing directory. For a container budget,
start with the actual request mix. The [offline comparison](method.md#compare-workloads-offline)
can estimate bytes allocated per second at an assumed rate. Check
[process peaks and collections](stream/http/latency.md) separately.
Throughput, allocation traffic, retained objects and resident memory
answer different questions.

## How long did each service run before measurement?

The main tests preserve the historical count of warmup requests per row.
The [ITI-38 study](stream/iti38/README.md) found that more warmup
changed generated .NET 11 throughput substantially with tiering enabled.
The [full warmup comparison](warmup/README.md) repeats all 38 workloads
on both runtimes with the usual counts and with a minimum of two
seconds per row. In the [offline tool](method.md#compare-workloads-offline)
select **HTTP warmup** to compare the two policies on the same host.

## Where to verify a result

| Question | Evidence |
| --- | --- |
| What ran and what changed? | [Revision and driver map](method.md#revisions-sdk-and-host), [integration inputs](verification/inputs.csv), [overlapping changes](verification/overlap.csv) |
| What happened in each HTTP run? | [Raw trials](stream/http/trials.csv), [ranges](stream/http/medians.csv), [loaded assemblies](stream/http/loaded.csv) and [runtime async comparisons](stream/http/comparisons.csv) |
| Did the driver or deployment affect the result? | [Calibrated and fixed jobs](micro/README.md), [Task lowering and longer warmup](await/README.md), [JIT events](tiers/events.csv) |
| Where did SOAP allocate? | [Attributes](attributes/README.md), [numeric reads](numbers/README.md), [adapter comparison](swap/README.md) and [CoreWCF buffer pools](warmup/soap/README.md) |
| How do non-UTF-8 input, compression and attachments behave? | [Focused measurements](special/README.md) |
| How much did the ITI-55 test client allocate? | [Independent client and server combinations](special/README.md#what-changed-when-the-deferred-client-and-gateway-varied-independently) and [the name correction](special/name/README.md) |
| Can I inspect this locally? | [Check the tables](method.md#read-or-verify-the-archived-measurements) and [open a local comparison](method.md#compare-workloads-offline) |

All messages are synthetic. The runs exercise the listed versions and
contracts on Linux loopback. They establish neither conformance to an
entire healthcare profile nor capacity on a production network. See
[feature scope](../../FEATURES.md) and [conformance limits](../../CONFORMANCE.md).
