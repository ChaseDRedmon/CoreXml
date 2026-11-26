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
routing, public serializer fast path, runtime retry, or fallback is provided.
Both paths must use the same default native XML writer settings and return a
string through StringBuilder/StringWriter; the direct path avoids general
contract dispatch and scalar boxing, not the underlying System.Xml writer.

Before any samples, both paths independently execute against literal XML for
minimum/maximum integers, both booleans, empty and null strings (null uses
`xsi:nil`, not empty content), escaping, CR/LF/tab and Unicode. The measured
fixture and both endpoint outputs are also checked. Any mismatch aborts;
verify-only emits no timing samples. These checks are executable gates, not
claims that they have already passed.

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
