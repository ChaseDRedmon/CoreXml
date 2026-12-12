# Allocations and throughput across P7 and P12

On .NET 11.0.1 the source-generated pipeline used **18.0% fewer managed bytes per request** across the three fresh product revisions, using the geometric mean of 38 paired ratios. Most of this reduction was already in the merged baseline. The additional P7/P12 changes had a much larger effect on clients reading XML in a single-processor environment or converting non-UTF-8 bodies than on the default loopback server.

[Per-operation history](pipelines.md) · [Tail latency, transport, GC and isolated RSS](latency.md) · [Method](method.md) · [Code and binary identity](revisions.md)

## What changed between revisions

The first column of changes compares the product immediately before #584 with the code through #587. This interval includes #584, #548, #586, #585 and #587 in merge order. The second compares #587 with the [nine-PR candidate](components.csv). The final column spans both sets of changes. Each cell gives **change in managed B/request, then change in requests/s**. Negative allocation changes are savings. The geometric mean gives each workload equal weight. Traffic mix determines the result for a real service.

| Runtime | Mode | Before #584 → #587 | #587 → P7/P12 | Before #584 → P7/P12 |
|---|---|---:|---:|---:|
| .NET 11.0.1 | Native | +0.04%, −0.33% | −0.09%, +1.33% | −0.05%, +1.00% |
| .NET 11.0.1 | Reflection | −17.89%, +6.48% | +0.15%, −1.00% | −17.76%, +5.41% |
| .NET 11.0.1 | Source generation | −17.58%, +4.24% | −0.50%, +4.75% | −17.99%, +9.20% |
| .NET 10.0.8 | Native | +0.06%, +0.36% | −0.06%, +2.45% | −0.01%, +2.82% |
| .NET 10.0.8 | Reflection | −17.64%, +8.62% | +0.03%, −0.04% | −17.62%, +8.58% |
| .NET 10.0.8 | Source generation | −17.60%, +4.56% | +0.04%, +2.05% | −17.56%, +6.70% |

These are observations from one host. Native uses the same product-independent serializer at each revision. Its variation provides a control for machine noise. For example, the latest .NET 10 throughput change with source generation was smaller than the change in the native control. Three repetitions cannot establish a statistically significant speedup. Review [the raw trials](e2e-runs.csv), [medians and ranges](e2e-medians.csv) and [paired deltas](e2e-delta.csv) before interpreting small differences. The historical P9 .NET 10 measurements are shown separately in [the pipeline tables](pipelines.md).

### End-to-end limits

* On .NET 11.0.1, generated serialization gave higher measured throughput on all 38 operations and lower managed allocation on 37. The exception was the 1 MiB CoreWCF SOAP order. It used 10,226,212 B/request versus 10,180,768 for native, a 0.45% difference with overlapping ranges. It served 88.1 requests/s versus 31.4. Its isolated peak was 131,376 KiB versus 135,108 KiB. Neither RSS nor per-request bytes predicts the other.
* Reflection on the 5,000-entry FHIR GET used 380,730 B/request on .NET 11.0.1, compared with 253,949 for native and 96,062 for source generation. For the same payload on POST, the generated path still used 23,911,647 B/request. The application materializes the Bundle.
* The measured SOAP 1.2 healthcare paths use text encoding. The 250 KB ITI-39 operation delivered 743.92 MiB/s with generated serialization and 556.49 MiB/s with native. The corresponding MVC rates were 1,036.13 and 104.87 MiB/s. These loopback rates include request and response bytes. They do not establish MTOM behavior or network capacity.

## Single-processor and encoding costs

A matched [128 MiB managed-heap experiment](constrained.csv) isolated the list-buffer change in [#593](https://github.com/ChaseDRedmon/System.Text.Xml/pull/593). At one advertised processor on both runtimes, generated UTF-8 reads of 500 directory entries fell from **9,254,512 to 2,287,448 B/op**. Collections across 40 operations fell from 38 / 34 / 2 to 8 / 0 / 0 for generations 0 / 1 / 2. With 24 advertised processors, pool reuse was already good and the same change added 5,128 B/op. For 50 entries it saved 148,479 B/op at one processor and added 641 B/op at 24. The [processor and pool sweep](pressure.csv) records the sensitivity of this result to runtime configuration.

The following [public HttpContent measurements](http.csv) include all P7 and P12 changes, with one advertised processor and a known body length. The 500-entry directory is synthetic and representable in all six encodings. Its UTF-16 bodies are twice as large as its UTF-8 and single-byte representations. These cases measure conversion cost and do not estimate how frequently healthcare networks use any charset.

| .NET 11.0.1 read | Before B/op | After B/op | Gen 2 per 1,000 before → after |
|---|---:|---:|---:|
| UTF-8 | 9,254,512 | 2,287,448 | 0 → 0 |
| UTF-16LE | 12,702,022 | 2,287,488 | 250 → 0 |
| UTF-16BE | 12,702,168 | 2,287,488 | 300 → 0 |
| Latin-1 | 11,840,302 | 2,287,656 | 300 → 0 |
| US-ASCII | 11,840,290 | 2,287,656 | 300 → 0 |
| Windows-1252 | 11,840,262 | 2,287,624 | 300 → 0 |

All 180 non-UTF-8 combinations used fewer managed bytes. Of the 52 UTF-8 controls, 11 improved, 39 were unchanged and two increased slightly. See [all trials before](pre-http-runs.csv) and [after](post-http-runs.csv). Use the [HTTP-only read](isolated-reads.csv) and [write](isolated-writes.csv) experiments to distinguish the core buffer improvement from the encoding changes. UTF-16 wire lengths can change by two bytes where [#596](https://github.com/ChaseDRedmon/System.Text.Xml/pull/596) corrected the BOM.

For [suspending I/O](suspending.csv), the 1 MiB .NET 11.0.1 UTF-16LE generated read used 7,448,536 B before and 4,396,560 B after. The write used 4,190,584 and 3,157,576 B. Enumeration first returned an item at 2,932 and 2,050.5 µs respectively. The decoder consumed all 1,048,578 bytes including the BOM before exposing the first item in **both** runs. This preserves the late-invalid-byte failure contract. The UTF-8 control could return its first item before EOF. The timing is a single suspension trial. Replaying retained characters and preflighting the serialized string still require storage proportional to input size. Sampled heap and process high-water marks can increase even when allocated bytes decrease.

[Large allocation samples](large-object-ticks.csv) distinguish stream growth, decoding, encoding, pooled characters and the remaining serializer string. The stack extracts for [50 entries before](pre-50.csv), [50 after](post-50.csv), [500 before](pre-500.csv) and [500 after](post-500.csv) show selected application frames. A tick count is a sample, so use the byte counters for the amount saved.

## Serializer and diagnostic runs

All 367 steady-state cases in 34 families matched by workload and input across the new measurements. Allocated bytes per operation fell in 16, held steady in 336 and rose in 15. This count includes benchmark corrections. In 245 baseline and 253 candidate rows the coefficient of variation exceeded 5% despite 24 warmup iterations. Of 187 historical overlaps, 148 share the wire identity without a recorded harness change. The differing jobs limit timing comparisons.

Excluding the five corrected sequence benchmarks leaves **362 comparable cases**. Managed bytes fell in 11, held steady in 336 and rose in 15. At 100,000 items, removing the benchmark's per-event callback saved 38,400,192 B/op by itself. The largest increase was in the unchanged native suspended reader, from 408,530 to 444,960 B/op. The corresponding System.Text.Xml read moved from 165,328 to 165,329 B/op. The largest remaining increase in our reader was 1,398 B on a 10,282,410 B stream read of 10,000 items. The [historical comparison](history-to-post.csv) has 91 lower, 45 unchanged and 12 higher allocation results among the 148 cases with matching work and payload. The [HTTP and constrained-process results](#single-processor-and-encoding-costs) capture savings that the default serializer jobs rarely expose.

* [DefaultJob before and after, alongside P4-R3](default-comparison.csv) covers all 16 flat and borrowed-stream cases. [Original measurements and any repeats](default.csv) keep timing variation visible.
* [All 367 cases before](pre-warm.csv) and [after](post-warm.csv) use a separate extended warmup job, with [paired changes](pre-to-post.csv). [P4-R3 to the baseline](history-to-pre.csv) and [P4-R3 to the candidate](history-to-post.csv) match historical identities where available. Check the input hash, harness and job before using a comparison. The #498 token projection changed work, and [#591](https://github.com/ChaseDRedmon/System.Text.Xml/pull/591) removed per-event delegate creation from the sequence benchmark. Its large reduction is a benchmark correction. The [direct callback probe](token.csv) isolates that effect.
* [Cold runs before](pre-cold.csv) and [after](post-cold.csv), [fresh-process diagnostics before](pre-fresh.csv) and [after](post-fresh.csv) and [fixed loops before](pre-loops.csv) and [after](post-loops.csv) cover separate initialization, retention and throughput questions.
* The [direct comparisons](direct.csv), [text trials](text.csv) and [64 KiB SOAP writes](soap.csv) have two separate pairs of revisions. Between #585 and #587 the direct SOAP loop went from 175,928 to 1,168 B/write and 555 to zero Gen 2 collections over 10,000 writes on .NET 11.0.1. This isolates binary part formatting. The full CoreWCF HTTP round trips above also include the binding, envelope, transport and client.

## Verification scope

The combined candidate passed 38,226 local test executions across 28 test reports in Release and Debug, the core and CoreWCF solution builds, the benchmark preflights, integration verification and CLI checks. Local package consumers verified the matching libraries. Separate trimmed and NativeAOT applications ran on Linux x64 for selected generated core, HTTP and MVC contracts on .NET 10 and 11. This evidence excludes general AOT support and CoreWCF AOT. The hosted verify workflow was disabled during the run. No packages were published.

[Probe input hashes](probe-hashes.csv) identify the underlying assemblies. Use `sha256sum --check SHA256SUMS` from this directory to check the included evidence.
