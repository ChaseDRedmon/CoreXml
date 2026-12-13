# Request quotas and SOAP fault classification

These are real UTF-8 HTTP exchanges between HttpClient and CoreWCF 1.9.2 on
loopback Kestrel. They extend the full pipeline benchmarks with malformed
requests and a small finite binding. See the
[package guide](../../../../src/System.Text.Xml.CoreWCF/README.md#request-faults-and-limits)
for the supported scope. All XML is synthetic.

## What changed on the wire

Both the [old adapter](https://github.com/ChaseDRedmon/System.Text.Xml/commit/ed99e1484b698efffb11b0539b9bc8a38560c3bf)
and the [candidate](https://github.com/ChaseDRedmon/System.Text.Xml/commit/9e4bee4a3bc4361cf4a47b13b2b276c7e6dde3ec)
used the same [host](../../../../tests/System.Text.Xml.CoreWCF.Tests/SoapInputHost.cs),
with array limit 4 bytes, string limit 4,096 and depth limit 16. Each row
in the following table was exercised in reflection (`Read`) and generated mode
on .NET 10.0.8 and 11.0.1. Each series has 88 matched probes per revision.
The second series reversed revision order and produced byte-identical JSONL
captures for the corresponding side and runtime.

| Input | Before, SOAP 1.1 / 1.2 | After, SOAP 1.1 / 1.2 | Service calls before → after per series |
| --- | --- | --- | ---: |
| Valid, four decoded bytes | 200 / 200 | 200 / 200 | 8 → 8 |
| Integer overflow, nil integer, enum, nested enum, invalid version, nested overflow, unknown member | InternalServiceFault / Receiver | Client / Sender | 0 → 0 |
| Malformed nested integer | DeserializationFailed / Sender | Client / Sender | 0 → 0 |
| Five decoded bytes | 200 / 200 | Client / Sender | 8 → 0 |
| Deliberate exception in the service | InternalServiceFault / Receiver | InternalServiceFault / Receiver | 8 → 8 |

All faults used HTTP 500. New SOAP 1.2 input faults also have the dispatcher
`DeserializationFailed` subcode. The malformed integer marker appeared in eight
old replies and zero new ones per series with exception details disabled.
The [checker](summary.py) matches request contents, expands fault names against
namespace declarations, checks status and dispatch count, validates the timing
matrix and compares loaded assemblies against the build manifests. See the
[old](a/base/net11.jsonl) and [new](a/candidate/net11.jsonl) .NET 11 exchanges.
Failures before the body formatter, explicitly targeted headers, reply readers
and converters that throw arbitrary application exceptions are outside this matrix.

The former dictionary chunk path could bypass the value limit.
The [whole-value reader](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.DataContractSerialization/src/System/Xml/XmlDictionaryReader.cs#L381-L446)
and [chunk reader](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.DataContractSerialization/src/System/Xml/XmlBaseReader.cs#L1126-L1152)
have different responsibilities. Tests also cover binary input, repeated chunks,
partial reads, sibling boundaries, reader reuse, skipped depth, text and attribute
accounting, rebuilt and collection options and forbidden writer markup.
The old copier and header helper are now test fixtures for the existing comparison
oracles. The core enum exception retains its type and message with a nested
XML error for input classification.

## Valid request costs

SDK 11.0.101, Release, CPUs 2–5, workstation GC, tiered PGO. Each runtime
ran in a fresh process per revision and series. Each SOAP host warmed each
operation for 257 calls. Six intervals of 512 calls alternated operation order,
for 24,576 measured calls per revision per series. Every reply was compared
against a verified success and each interval checked its invocation count.
Elapsed time and process-wide `GC.GetTotalAllocatedBytes(true)` include the
client, HTTP, service and verification. Malformed probes ran outside the timed
intervals. These are medians of intervals. Detailed ranges and summed collection
counts are in [series A](a.csv) and [series B](b.csv).

| Runtime | SOAP | Mode | B/request A, old → new | B/request B, old → new | µs/request A, old → new | µs/request B, old → new |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| 10 | 1.1 | Reflection | 15,422 → 15,419 | 15,343 → 15,426 | 180.9 → 186.9 | 182.8 → 180.5 |
| 10 | 1.1 | Generated | 15,544 → 15,542 | 15,487 → 15,536 | 185.8 → 187.2 | 183.1 → 186.4 |
| 10 | 1.2 | Reflection | 16,063 → 16,078 | 16,045 → 16,045 | 165.1 → 168.5 | 178.5 → 171.0 |
| 10 | 1.2 | Generated | 16,192 → 16,467 | 16,169 → 16,202 | 168.3 → 172.7 | 179.8 → 170.1 |
| 11 | 1.1 | Reflection | 15,431 → 15,443 | 15,442 → 15,433 | 200.2 → 198.1 | 193.9 → 194.5 |
| 11 | 1.1 | Generated | 15,566 → 15,567 | 15,552 → 15,558 | 199.7 → 199.0 | 198.8 → 195.5 |
| 11 | 1.2 | Reflection | 16,149 → 16,117 | 16,248 → 16,129 | 200.7 → 204.1 | 203.5 → 202.3 |
| 11 | 1.2 | Generated | 16,262 → 16,261 | 16,404 → 16,234 | 203.2 → 212.5 | 203.2 → 206.6 |

The largest increase was 275.58 B/request in .NET 10 generated SOAP 1.2
in A, then 32.44 B/request in B. Both series show a small time increase
for generated SOAP 1.2 on .NET 11. A finite context can require reading
numeric text before conversion. These small and variable differences do
not isolate that cost or establish a general speedup.

## Reproduce

From this directory, run `sha256sum --quiet -c probe.sha256` and
`python3 -I -B summary.py a | diff -u a.csv -`, then repeat for `b`.
For a fresh run, use two clean detached worktrees at the linked source
commits and an empty external output directory. Set `base`, `candidate`
and `out` to their absolute paths.

```sh
bash run.sh "$base" "$out/base" 2-5 "$candidate" base
bash run.sh "$candidate" "$out/candidate" 2-5 "$candidate" candidate
python3 -I -B summary.py "$out"
```

Use a fresh directory for the reverse order. Each revision uses the same
fixture from the candidate checkout. Build artifacts stay outside the tree.
Both solution builds followed 808 CoreWCF tests and 3,570 selected core
tests across Debug and Release and the two targets. The core filter matched
`EnumWire`, `WarningConsumerBindingTests`, `Scalar`, `Nullability`, `Nil`
or `SourceGenEnum` in the fully qualified name.
