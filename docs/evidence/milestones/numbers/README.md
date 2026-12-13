# SOAP numeric allocations and HTTP results

The selected reader at `455eb8b` allocated **13,168 fewer bytes per read**
of a generated 256-line order on both runtimes. This is a 7.23% reduction
from the corrected attribute reader at `e3d4525`. In the balanced direct test,
the order took 5.29% longer on .NET 11.0.1 and 1.13% longer on .NET 10.0.8.
The HTTP results below include application and transport work.

[Latency, GC and memory](latency.md) · [History by workload](../pipelines/history.md) ·
[Adapter comparison](../swap/README.md) · [Reproduction](../method.md)

## Why the order allocated

The [finite-limit reader](https://github.com/ChaseDRedmon/System.Text.Xml/issues/657)
needed the decoded length of each number. Typed dictionary conversions lose
leading zeros, spaces and other lexical details. Reading the value as a string
and then calling `XmlConvert` preserved the charge and created short-lived
strings. Decimals also allocated on the diagnostic unbounded path.

The new implementation drains a plain text node using
[`ReadValueChunk`](https://learn.microsoft.com/dotnet/api/system.xml.xmlreader.readvaluechunk)
until it returns zero. It leaves room for a surrogate pair before each call.
One reusable buffer of 64 UTF-16 code units serves ordinary numeric text.
The adapter clears it in a `finally` block. Long lexical forms may need
additional storage. The reader accounts for every chunk against both
`MaxStringContentLength` and the remaining document limit. The binding
quotas and the default document limit stay in effect.

The adapter uses invariant span parsing with the same number styles as
the [.NET 10](https://github.com/dotnet/runtime/blob/v10.0.8/src/libraries/System.Private.Xml/src/System/Xml/XmlConvert.cs#L800-L879)
and [.NET 11](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.Xml/src/System/Xml/XmlConvert.cs#L800-L879)
XML conversions for Int32, Int64 and decimal. The dictionary reader handles
typed binary values and mixed content. The unbounded and non-chunking paths
remain available. The [regressions](../../../../tests/System.Text.Xml.CoreWCF.Tests/ChargedNumberTests.cs)
compare values, signed decimal bits, exception types, nested content, character
limits, segmented input and the position of the following SOAP part.

## Direct measurements

The original wire request contains 38,628 UTF-8 bytes. The order, its 257
integer values and its 257 decimal values run as three independent cases.
Each scalar batch has its own reader setup. Adding the scalar results does
not reconstruct the order result.

| Operation | Corrected B | Selected B | Saved B | .NET 11 µs before → after | .NET 10 µs before → after |
| --- | ---: | ---: | ---: | ---: | ---: |
| Generated order | 182,072 | 168,904 | 13,168 | 474.65 → 499.74 | 473.64 → 478.98 |
| Int32 batch | 7,024 | 2,048 | 4,976 | 32.27 → 34.77 | 32.18 → 34.43 |
| Decimal batch | 10,320 | 2,048 | 8,272 | 47.16 → 46.94 | 44.49 → 48.35 |

The [balanced test](selection.csv) used one compiled program per runtime and
changed only the adapter DLL. It ran all six orders of the corrected reader,
the first numeric implementation `5a7ac32` and the selected reader. The
revised implementation uses the known element boundaries on its common path.
It beat the first implementation in 10 of 12 paired order timings with the
same allocation benefit. Each process measured three intervals after warmup.
The table uses the median of six process medians. See the
[324 intervals and binary fingerprints](selection.json).

The [separate allocation study](probes.csv) also checked the XUA, ITI-55,
ITI-38 and ITI-39 parts and the synthetic unbounded control. For the selected
adapter the four part allocations matched the corrected reader. In a separate
.NET 11 trace, the corrected reader had 329 integer and 519 decimal string
samples on the XML decoder path. The selected reader had no matching samples
among 5,846 allocation ticks. No events were lost. A missing sample cannot
prove that an operation allocates nothing. See [trace counts](trace.csv)
and [the underlying observations](probes.json). The `final-numbers` finite trace
records 5,846 ticks with no matching buckets, so it contributes no rows to
the per-method table. The reported bytes come
from untraced operations with `GC.GetAllocatedBytesForCurrentThread()`.

## What changed over HTTP

The six Release hosts measured 1,071,144 requests in 54 sessions.
Each row below compares the same application scenario on `fc8ac49` and
`455eb8b`. The fixed harness uses the P7/P12 inputs. The updated harness
uses the contracts from the combined branch. The measurements include
both Kestrel and its caller. See [all 2,052 trials](trials.csv),
[paired medians](paired.csv) and [control groups](paired-summary.csv).

| .NET 11.0.1 source-generated call | Inputs | B/request before → after | Requests/s before → after |
| --- | --- | ---: | ---: |
| SOAP 1.1 order with 256 lines | Fixed | 202,641 → 188,152 | 2,021.0 → 1,745.7 |
| SOAP 1.1 order with 256 lines | Updated | 202,367 → 189,196 | 2,062.5 → 1,528.4 |
| SOAP 1.1 order around 1 MiB | Fixed | 10,278,913 → 9,761,902 | 85.9 → 81.3 |
| SOAP 1.2 ITI-55 with XUA | Fixed | 47,207 → 41,775 | 4,525.9 → 4,318.9 |

The 12 fixed SOAP cases on .NET 11 used 4.10% fewer managed bytes per
request with source generation. Rates fell 5.71%. Both figures are geometric
means of workload ratios. Native throughput fell 4.42% over those same
workloads. Sequential whole-application runs include variation in the host.

The [adapter-only comparison](../swap/README.md) isolates the change more
closely. Six pairs on each of two workloads and two runtimes gave 24
comparisons of the numeric reader with the corrected attribute reader.
All 24 used fewer bytes with source generation. All six pairs for the
.NET 11 large order and all six pairs for the .NET 10 order with 256
lines had lower rates. The reductions in median rate were 4.72% and
6.11%, respectively. The .NET 11 order with 256 lines had a higher
median rate, but only three of six individual pairs ran faster.
These results support using the optimization to reduce garbage under
finite quotas. Check CPU headroom on services dominated by large orders.

## Verification

Both configurations and frameworks passed [40,862 test executions](verification/tests.csv).
The [gate logs](verification/checks.csv) identify the solution builds,
package checks, diagnostic controls and trimmed and Native AOT smoke runs.
See [assembly identities](verification/solution-copies.csv),
[dependency audit](verification/dependencies.csv) and
[metadata exchanges](verification/metadata.csv). For validation limits
and retained warnings, see the [combined checks](../verification/README.md).

The next [Task await comparison](../await/README.md) builds on this revision.
