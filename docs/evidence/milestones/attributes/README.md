# SOAP attribute allocations

The generated SOAP reader reduced allocations by **5,328 bytes** for the
separately measured XUA header and ITI-55 part together. The original
end-to-end .NET 11 run on that input saved 5,378 B/request. Its median
throughput was 5.9% lower. The updated healthcare input gave a different
throughput result. See [the matched adapter runs](../swap/README.md) for
a comparison that balances the order of the readers.

This directory records the first implementation at `0204610`. It predates
the cursor correction in [#658](https://github.com/ChaseDRedmon/System.Text.Xml/pull/658).
Use [the final tables](../numbers/README.md) for the reader that includes
both that correction and numeric reuse.

## Where the memory went

The finite character limit introduced eager accounting for all SOAP part
attributes. The initial pass called `GetAttribute(i)` and charged the decoded
UTF-16 length. The generated contract then moved over the same attributes
and asked for `Value`. The text dictionary reader could decode and allocate
those strings again. See the runtime's [attribute lookup](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.DataContractSerialization/src/System/Xml/XmlBaseReader.cs#L611-L614),
[reader value](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.DataContractSerialization/src/System/Xml/XmlBaseReader.cs#L1743),
[node decoding](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.DataContractSerialization/src/System/Xml/XmlBaseReader.cs#L2330-L2344),
and the [reader change](https://github.com/ChaseDRedmon/System.Text.Xml/compare/fc8ac49ef908607ea04024d0a2dcb13aba44cc1f...02046109f77eaaf30b9e75ef3a0eb7e10e6c42af).

The reader keeps at most four decoded values of at most 256 UTF-16 code units
each. All attributes still count toward the limit, including skipped values,
namespace declarations and attributes beyond the four slots. The generated
sequential scan can read the cached values. Other access paths fall back to the
underlying reader. Chunk reads preserve the underlying cursor behavior. The
adapter releases the references when leaving the element or detaching.

## Controlled reads

Both .NET 10.0.8 and .NET 11.0.1 returned the same median managed bytes per
operation. The part tests use the original generated contract and payload,
a warmed code path and a single advertised processor. Each measured
operation creates its own dictionary reader, including the order test.

| Input | UTF-8 wire B | Combined | Prototype | Saved |
| --- | ---: | ---: | ---: | ---: |
| XUA part | 3,871 | 25,704 | 22,360 | 3,344 |
| ITI-55 part | 2,443 | 18,840 | 16,856 | 1,984 |
| ITI-38 part | 1,019 | 12,000 | 11,328 | 672 |
| ITI-39 part | 334 | 6,296 | 6,296 | 0 |
| Order with 256 lines | 38,628 | 182,072 | 182,072 | 0 |

[Direct results](probes/summary.csv) include an unbounded diagnostic control.
Only the synthetic part, order and scalar probes set `MaxCharactersInDocument` to `long.MaxValue`.
The normal runs leave it at 16,777,216. Both modes run twice in the order
finite, unbounded, unbounded, finite. Each process measures three intervals
per case. The framework and fixture assemblies match across the adapter
variants. See the [probe source](probes/parts/Program.cs) and the
[measured logs, input hashes and call stacks](probes/observations.json).

In the separate .NET 11 [allocation traces](probes/trace.csv), string samples
containing both the adapter `Value` getter and `XmlBufferReader.GetString`
fell from 839 to 29. The quota check remained visible in both runs. EventPipe
counts are samples. The byte estimates use untraced intervals and
`GC.GetAllocatedBytesForCurrentThread()`. Each part is an independent read.
The sum of two part savings is a diagnostic comparison with the HTTP result.

## End to end

Each row measures a complete generated CoreWCF SOAP 1.2 exchange for ITI-55
with XUA. The bytes include the client, transport and server. Values are
independent medians of three repetitions.

| Runtime | Input | Request B | B/request before → after | Req/s before → after |
| --- | --- | ---: | ---: | ---: |
| .NET 11.0.1 | P7/P12 | 6,688 | 47,207 → 41,829 | 4,525.9 → 4,257.9 |
| .NET 11.0.1 | Updated | 6,846 | 59,751 → 54,733 | 3,224.5 → 3,368.6 |
| .NET 10.0.8 | P7/P12 | 6,688 | 47,094 → 41,778 | 4,296.9 → 4,282.4 |
| .NET 10.0.8 | Updated | 6,846 | 59,598 → 54,785 | 4,314.4 → 4,657.7 |

Across the 12 generated SOAP workloads on the original .NET 11 inputs,
the geometric mean of B/request fell 2.78% and the geometric mean of req/s
fell 0.17%. These full suites ran sequentially. Timing can vary even for
unaffected operations. Compare [individual workloads](paired.csv),
[the three workload groups](paired-summary.csv), [latencies and collections](latency.md)
and [the 2,052 original trials](trials.csv). Fixture changes affect the
healthcare contracts. Match within the same input set.

## Correctness and recovery

The prototype passed [40,774 test executions](verification/tests.csv),
[the solution copy checks](verification/solution-copies.csv), the
[dependency audit](verification/dependencies.csv) and [integration gates](verification/checks.csv).
A later review found a cursor case missing from those tests. Reading
`<n a="outer">1<child a="inner"/>2</n>` as a scalar throws while the
underlying reader may already be on `child`. A converter that caught the
exception could read `outer` at the child's first attribute.

The correction at `e3d4525` drops cached values before an operation can
advance. The new test reproduced six failures on the prototype across
text, binary and wrapped readers and the two target runtimes. The
correction passed all 70 focused tests and 1,120 CoreWCF executions
across Debug and Release. See [the correction receipts](../corrected/receipts.json),
[the corrected direct probes](../numbers/probes.csv) and [the measurement method](../method.md).
