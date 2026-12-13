# How long should the HTTP benchmarks warm up?

A short warmup understated the throughput of the generated SOAP 1.2
ITI-38 query on this machine. The two-second minimum raised its .NET 11
median from **898 to 2,412 requests/s**, with very little change in
managed bytes per request. For a 256-line SOAP 1.1 order, the longer
warmup also changed the allocation result by **70,088 bytes per
request**. That increase affected the native control too.

Use the [original-count results](../stream/http/latency.md) to compare
revisions. Use these runs to see how much the measurement depends on
warmup. The two policies use the same library and driver. A higher rate
here is a change in what the benchmark observed with more preparation.
It gives no evidence of a code improvement between the two columns.

## What changed across all workloads?

Each cell with a percentage uses the geometric mean of 38 ratios of
medians, one per workload. Each median is based on four fresh runs.
The two count columns give equal weight to every workload.

| Runtime | Mode | Managed B/request | Fewer bytes | Requests/s | Faster |
| --- | --- | ---: | ---: | ---: | ---: |
| 11.0.1 | Generated | +0.51% | 19/38 | +24.82% | 33/38 |
| 11.0.1 | Reflection | +0.40% | 26/38 | +41.53% | 33/38 |
| 11.0.1 | Native | +0.46% | 26/38 | +47.36% | 32/38 |
| 10.0.8 | Generated | +0.07% | 19/38 | +19.80% | 32/38 |
| 10.0.8 | Reflection | +0.78% | 25/38 | +37.66% | 33/38 |
| 10.0.8 | Native | +0.67% | 26/38 | +49.23% | 35/38 |

Generated .NET 11 throughput increased in **all four pairs** on 27
workloads. The p95 fell in all four pairs on 26 workloads and p99 fell
in all four on 19. Five generated .NET 11 workloads had lower median
rates, including the 500-entry FHIR GET at 716.25 versus 722.55
requests/s. No generated workload had a lower rate in all four pairs
on either runtime. The [summary](summary.csv) separates MVC, SOAP 1.1,
SOAP 1.2 and the FHIR client.

## SOAP measurements

The following are medians for generated code, with the normal count
on the left and the two-second minimum on the right. Percentiles are
medians of four within-run percentiles. Each ITI-38 run measured 200
requests. Each order run measured 400.

| Runtime | Workload | Requests/s | Managed B/request | p95 ms | p99 ms |
| --- | --- | ---: | ---: | ---: | ---: |
| 11.0.1 | ITI-38, 50 results | 898.05 → 2,411.65 | 21,368.5 → 21,349.5 | 1.629 → 0.495 | 1.910 → 0.574 |
| 10.0.8 | ITI-38, 50 results | 1,046.00 → 2,570.15 | 21,350.5 → 21,507.5 | 1.558 → 0.455 | 1.969 → 0.509 |
| 11.0.1 | Order, 256 lines | 1,731.40 → 2,123.05 | 188,966.5 → 259,054.5 | 0.683 → 0.562 | 0.968 → 0.874 |
| 10.0.8 | Order, 256 lines | 1,961.15 → 2,020.90 | 188,858 → 253,126 | 0.604 → 0.605 | 0.892 → 0.897 |

The .NET 11 generated ITI-38 rate ranged from 479.5 to 1,307.8 requests/s
under the normal policy and from 2,321.4 to 2,444.7 after the longer
warmup. The latter involved 4,694 to 4,903 warmup requests per run,
up from 50. The [separate ITI-38 study](../stream/iti38/README.md)
used a fixed 2,048 warmups and included tiering controls and event traces.
It found optimized code loads during the shorter measurement. This
broader comparison changes warmup on every workload, including those
run earlier in the same process.

The .NET 11 generated order had identical wire sizes in both groups,
38,628 bytes for the request and 38,664 for the response. The longer
warmup increased managed allocation on all 24 pairs across runtimes and
modes. For generated code, Gen 0 collections rose from 10 to 15 per
1,000 requests in every pair. Gen 1 and Gen 2 held at zero. On the
1 MiB SOAP order, generated .NET 11 allocation instead fell in all four
pairs, with medians of 9,819,785 and 9,301,729 bytes.

The [allocation traces and pool comparison](soap/README.md) locate the
additional samples on CoreWCF's HTTP paths. On .NET 11 the 2 MiB pool
reduced generated allocation for the 256-line order by 24.43% relative
to the 512 KiB control, with about 4 MiB more managed heap after
collection. On the 1 MiB order the 8 MiB pool saved 44.97% of managed
bytes per request. The same settings gave little benefit on small
requests.

## How to read and repeat these runs

The [collector](measure.py) ran the same library at `42e0f4a` with the
driver from `265c075` on .NET 10.0.8 and 11.0.1. The two policies share
the same binaries per runtime. We alternated the order across four
rounds so each policy ran first twice per runtime. Each round ran three
suite processes per policy per runtime. The 48 suite processes measured
**952,128 requests** over **1,824 rows**.

* The ordinary policy uses the fixture count, with its original CSV.
  In the combined [trial export](trials.csv) its optional fields are blank.
* The longer policy retains the count and requires at least 2,000 ms
  before measurement. Its 912 rows completed 12,702,325 warmup
  operations. Elapsed warmup ranged from 2,000.000 to 2,444.738 ms.
  Warmup workers all finish before the forced collection and allocation
  counters. Wire lengths, concurrency and measured request counts
  matched. The FHIR client does not expose all transport fields. Peak
  RSS probes run in separate processes using their own original warmup.
* [Medians](medians.csv) includes rate and allocation ranges.
  [Changes](changes.csv) also reports the median of the four matched
  ratios and the number of pairs that went each way. That statistic can
  differ substantially from dividing two medians, especially for ITI-38.
* The allocation metric counts managed bytes in the whole process,
  including the client and background activity. It does not measure live
  heap growth. The observation window can be shorter than a second.
  Changes to GC, runtime compilation, pooling, connection state and
  earlier operations can affect the next row. Two seconds is a
  sensitivity check. It cannot establish steady state for every method.

See the [command line](../../../PERFORMANCE.md#checking-http-warmup-sensitivity)
and [full reproduction](../method.md#extended-warmup-on-all-38-workloads).
The [verifier](verify.py) checks the [run metadata](sessions.json),
regenerates the individual CSVs and recomputes each comparison.

## Verification before timing

The [test records](verification/tests.csv) cover 40,986 passing test
executions in Release and Debug with no failures or skips, including
36 executions of nine new cases. The first build caught MA0008 on the
internal warmup value type. The final revision declares automatic
layout. [Manifest hashes](verification/manifests.csv) retain both the
failure and the successful rerun. The [33 commands](verification/checks.csv)
include solution builds, checks on both [driver binaries](verification/drivers.csv),
rejected commands, preservation of an existing CSV, SOAP runs at the
default count and at 1 and 250 ms, and FHIR reporting.
