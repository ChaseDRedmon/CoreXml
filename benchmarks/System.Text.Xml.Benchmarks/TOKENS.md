# Equivalent UTF-8 token probe (#9 / #155)

Source-only addition; not executed or approved as a performance gate.
After the coordinator's separate Release build, invoke the built application directly
(no build/restore implicit in these commands):

```sh
# Preflight all three fixtures; no warmup or measurements.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens --verify-only
# Bounded tiny-only smoke measurement, independent of the old serializer suite.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens --tiny 10
# All finite sizes, six rotated rounds; default count is 100, maximum 10000.
dotnet benchmarks/System.Text.Xml.Benchmarks/bin/Release/net10.0/System.Text.Xml.Benchmarks.dll --tokens 100
```

Keep stdout JSON and stderr separately in a new evidence directory for each invocation;
retain failures. No command above was executed by the source author. Debug builds reject
measurements but permit verify-only. The original serializer mode is unchanged.

## Frozen work and checks

`TokenBenchmarks.Create` is the independent literal wire/event oracle, not output from
either measured implementation. Retain this source, its exact Git revision/diff, command,
runtime/SDK, host/CPU, power/affinity/tiering/GC settings and emitted JSON together before
using results. Generator has no random seed: parameters are 2, 160 and 10000 identical
item/empty pairs. JSON reports actual byte sizes, SHA-256 of UTF-8 wire, event count and
SHA-256 of the JSON-serialized expected ordered Token array. Preserve those fixture
identities across comparison revisions; do not regenerate different oracles to improve results.

Wire is strict BOMless UTF-8, no declaration, namespaces, lexical nodes, indentation or
inter-element whitespace. Attribute order is fixed. Ampersand, less-than and attribute
quote are escaped; CR and attribute LF/tab use uppercase hexadecimal references.
Text LF remains literal. Supplementary Unicode is literal UTF-8. Empty elements use
explicit `<empty></empty>` in both writers (public empty Text call/native FullEndElement),
never comparison-only whitespace/empty-tag normalization. Both readers see identical
bytes, decode references and consume to final EOF. Native attributes are traversed in
wire order. Both return owned public Token arrays; native traversal materializes the same
start/attribute/text/end representation, including synthetic ends for short empty syntax.

Every output is compared byte-for-byte or by full ordered Token equality against the
independent oracle before ANY warmup and again after measurement. Deliberate byte,
value and order mismatches must reject. Hashes, comparisons and JSON serialization occur
outside timed loops. Native DTDs/resolution are disabled. Public defaults retain finite
reader limits; writer limits are depth64/name1024/attributes256/document67108864 bytes.
Native has character checking/document conformance and a 67108864 character quota;
its quota units and namespace processing are not identical policy machinery. This is
common supported grammar work, not adversarial-policy equivalence.

Per-document costs include fresh construction, buffers and owned results. Public writer
uses ArrayBufferWriter; native requires MemoryStream plus XmlWriter flush/dispose. Both
copy to byte[]. Public reader feeds one final span; native reads a borrowed byte-backed
MemoryStream. These required wrappers are included, not subtracted. Each operation warms
1000 times. Six rounds rotate order; larger-case counts divide the requested count by
10/100 with a minimum of one. KeepAlive consumes every result. Raw trials retain count,
Stopwatch ticks, managed thread allocations and GC collection deltas; medians report
ns/document and B/document, without suppressing outliers.

## Limits

This is the existing harness's bounded warm-probe methodology, NOT the complete proposed
`docs/UTF8-TOKENS.md` performance protocol. In particular, no automatic 250ms calibration,
15 batches/three fresh processes, cold timing, segmented sequences, stream adapters,
namespace/lexical strata, deep/many-attribute coverage, historical experimental-baseline
execution, confidence intervals, variability adjudication or migration/optimization
threshold enforcement is provided. Repeating commands does not itself establish those
gates. Large-case warmup can be expensive; use `--tiny` for a bounded smoke invocation.
Managed thread counters omit native allocation; GC deltas are process-wide. No isolation,
zero-copy, serializer replacement, throughput superiority, backend adoption, certification,
package consumption or AOT claim follows. A fresh review and coordinator-authorized runtime
verification remain necessary before treating any output as evidence.
