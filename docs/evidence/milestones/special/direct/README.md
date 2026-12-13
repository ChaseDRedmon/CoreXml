# Direct serializer, SOAP and MVC controls

These small controls run separately from the [Kestrel pipeline results](../../pipelines/history.md).
The twelve probe sources and projects match the earlier P7/P12 study byte for
byte. We compiled them against each revision in Release. The ASP.NET Core
and CoreWCF adapters use the corresponding core DLL. The [SOAP
probe](soap/Program.cs) uses an internal constructor whose parameter list
changed between revisions, so the two drivers are compiled separately.

| Table | Measured work | Allocation counter |
| --- | --- | --- |
| [Direct](tables/direct.csv) | 33 cases per runtime, including F# types, streams, pipes, MVC formatter selection and XML or binary SOAP bodies and headers | Calling thread |
| [Text](tables/text.csv) | 30 cases per runtime including durations, names, dictionaries, document types and validation | Calling thread |
| [MVC](tables/mvc.csv) | A loopback Kestrel POST with one client, full response and a check for a retained collectible type | Whole process |
| [SOAP body](tables/soap.csv) | A 64 KiB byte array written to a reused stream by the CoreWCF body serializer | Calling thread |

## Comparison

The `post` tree is `93d1f06bb862` at `df6ece1cd9d5`. The `combined`
[input](logs/combined.identity) includes the remaining milestone work.
On both .NET 10.0.8 and .NET 11.0.1 the [runner](measure.sh) launches the
first three probes in four batches, alternating the revision order between
pairs. The earlier controls advertised six processors and disabled tiered
compilation. These do the same. Direct runs use CPU 2, text runs CPU 3 and
MVC runs CPUs 0, 1, 3 and 5.

- Direct timings use two sets of seven intervals. The byte result is the
  midpoint of the two per-process medians. XML output uses 87,414 bytes for
  the SOAP payload and binary uses 65,557. The probe reads the bytes back and
  compares the original payload before measurement.
- Text case order rotates after every round. We keep rounds 2 through 9 from
  each process, giving 16 measured intervals.
- The MVC probe checks every response, warms up with 100 requests and takes
  seven intervals of 500 requests in each process.
- For those three tables, `median_ns` is the median time per operation and
  `cv_pct` is the sample standard deviation divided by the mean as a percentage.
  The median uses all retained interval means. Large variation weakens any
  timing claim. `B_change` is combined minus post.
- The separate SOAP body experiment uses .NET 11.0.1 with tiered compilation,
  workstation GC, CPU 10 and a 128 MiB managed heap limit. Each of four
  processes performs a wire check, 2,000 warmups, a forced collection before
  measurement, 10,000 measured writes and another wire check. The raw counts
  are per process. [Historical measurements](../../../p7-p12/soap.csv)
  used the same payload and loop.

## Verification

Verify the archived [source hashes](inputs.sha256), assembly copies, workload
keys, runtime identities and intervals from this directory with
`python3 -I -B verify.py`. The [logs](logs) retain all process results,
including initialization lines. The absolute path to the core DLL was removed
from text reports. To make a fresh run, follow the [host prerequisites](../../method.md)
and use a directory outside the repository that does not yet exist.

```bash
bash measure.sh "$repo" "$(head -1 ../../micro/product.txt)" "$new_results"
```

Use the new `logs` and `tables` directories together. New builds can produce
different assembly hashes. The historical dependency graph is for comparison
only. These timing runs keep NuGet audit traffic separate from measurements.
