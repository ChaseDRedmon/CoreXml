# Fixed scalar write-cost probes

`--write-cost [--verify-only]` retains the original
`flat-scalar-write-cost-v1` schema and generated-metadata versus handwritten
control semantics. It is not a generated-handler measurement.

`--generated-write-cost [--verify-only]` selects the separate
`flat-scalar-generated-write-cost-v1` profile. It compares
`Serializer.Serialize<WriteCostSample>` with generated metadata against the
actual build-time `GeneratedWriteCostHandler.Serialize(WriteCostSample)` in the
same namespace. That generated symbol is a required integration dependency:
absence must fail compilation, never select a handwritten substitute.

This command admits only the exact sealed fixture and frozen default options,
before constructing models or producing XML. No caller options, configurable
routing for the direct handler, runtime retry, or fallback is provided.
Both paths return a string through StringBuilder/StringWriter, but the public
serializer uses the candidate writer with empty converter registrations and the
direct benchmark handler uses native System.Xml.XmlWriter. The direct path also
avoids general contract dispatch and scalar boxing. This is not a matched-native
backend measurement.

Before any samples, both paths independently execute against literal XML for
minimum/maximum integers, both booleans, empty and null strings (null uses
`xsi:nil`, not empty content), escaping, CR/LF/tab and Unicode. The measured
fixture and both endpoint outputs are also checked. Any mismatch aborts;
verify-only emits no timing samples. These checks are executable gates, not
claims that they have already passed.

## Generated UTF-8 verification (not timing)

`--verify-generated-utf8` accepts no additional arguments. It directly calls the
required build-time `GeneratedWriteCostHandler.WriteUtf8(IBufferWriter<byte>,
WriteCostSample)` and compares against actual generated-metadata
`Serializer.Serialize(Stream, value, frozenOptions)` with both empty converter
registrations (ordinary candidate) and one unrelated Guid registration (explicit
native control, fail if invoked). Missing generated output
must fail compilation; no handwritten substitute or configurable model API exists.

Independent BOMless UTF-8 literals pin supplementary Unicode, escaping, CR/LF/tab,
integer extrema, both booleans, empty content and null/nil. The null case pins
separate token `/>` and native ` />` spelling; nothing rewrites either output.
These are executable expectations, **not observed results until execution**.
Real System.Xml reader events (expanding empty-element events only) and generated
metadata deserialization check structure and values. A borrowed sink retains its
prefix and accepts a suffix after return; a bounded sink checks propagated
failure and retained partial bytes. Capture buffers are verifier-owned, not a
handler implementation strategy. Independent emitted-source review must establish
that the handler uses the token writer directly, without fallback or whole-document
buffering; the finite sink checks alone cannot establish allocation behavior.

JSON records exact per-case SHA-256, byte lengths, byte equality, literal checks,
reader/value checks and `verified-byte-equal` versus `semantic-only-between-paths`.
Existing `Native`, `ByteEqual` and `Comparison` fields retain the true native
comparison; `Ordinary` and `OrdinaryByteEqual` separately identify actual candidate
output, with literal and event checks required for both.
A mismatch throws before any success report. No timing, performance result,
general serializer parity or execution-readiness claim follows from this route.
After the coordinator-authorized build, run separately and retain stdout, stderr
and exit status (including failures):

```sh
dotnet System.Text.Xml.Benchmarks.dll --verify-generated-utf8
```

## Coordinator-authorized execution only

After generator integration, source review and authorization for the SDK gate,
build Release separately. With the resulting executable assembly:

```sh
dotnet System.Text.Xml.Benchmarks.dll --generated-write-cost --verify-only
dotnet System.Text.Xml.Benchmarks.dll --generated-write-cost
```

Reuse the baseline methodology: run each measurement in a fresh process under
an external hard timeout, retaining separate raw JSON, stderr and exit status
for every attempt, including failures. Do not pool trials across processes or
discard slow samples. Record exact source/build identity, runtime, OS and host
conditions. Replicate processes before interpreting medians.

Each process reuses 1,000 warmups per operation, paired calibration to at least
250 ms for both operations, one frozen iteration count and 16 rounds with
alternating paired order. Raw calibration/trial samples, elapsed ticks,
thread-managed allocations and process-wide collection counts are retained.
Cooperative batch/run limits and their overhead are unchanged; they cannot
interrupt one blocked synchronous call.

This is a bounded warm flat-model probe, not cold-start, general handler
compatibility, configurable options, allocation-stack attribution, CPU-isolated
statistics, backend superiority, AOT safety or issue/milestone acceptance.
No fallback demonstration is included because this benchmark does not authorize
such a feature. Compilation, literal preflight and measured execution remain
separate evidence requirements; source authorship alone proves none of them.
