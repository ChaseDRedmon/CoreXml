# Did the differences survive a change in run order?

The historical comparison measured each revision separately. To check
whether the result depends on when the builds ran, we went back to the
**same four Release hosts** for P7/P12 and the Task await revision.
Each host ran the original 38 workloads in all three modes four more times.
Each build ran first twice per runtime. The [48 suite processes](sessions.json)
completed 952,128 measured requests. [All 1,824 observations](trials.csv)
are separate from the first comparison. See [the later repeat](../stream/README.md#reversing-the-launch-order) for the streaming reader change.

## What changed

Each pair of percentages gives **managed B/request and requests/s**, from
P7/P12 to `2d8eb59`. We took the median of each metric for each workload
and build, then the geometric mean of the 38 ratios. This gives an equal
vote to a flat POST and a 10 MiB order. The last two columns count cases
where all four rounds agreed on the direction of the change.

| Runtime | Mode | [First study](../await/http/summary.csv) | [Alternating order](summary.csv) | Fewer B/request in all four | Slower in all four |
| --- | --- | ---: | ---: | ---: | ---: |
| 10.0.8 | Native | +0.07% / +0.44% | −0.02% / +2.24% | 3 | 0 |
| 10.0.8 | Reflection | −5.79% / −4.26% | −5.97% / −0.66% | 22 | 6 |
| 10.0.8 | Generated | −0.46% / −2.07% | −0.11% / −1.76% | 21 | 9 |
| 11.0.1 | Native | +0.10% / −0.30% | −0.03% / +1.88% | 1 | 3 |
| 11.0.1 | Reflection | −7.24% / −3.10% | −7.24% / −3.22% | 24 | 5 |
| 11.0.1 | Generated | −0.63% / −3.97% | −0.94% / +0.28% | 23 | 11 |

For generated .NET 11 code, the sign of the throughput result changed.
The four rounds separately gave −3.19%, −0.16%, +0.51% and −1.36%.
Giving each round and each workload equal weight, the geometric mean over
152 paired observations was −1.06% for throughput and −0.75% for managed
bytes. The ratio of four-run medians differs from the average of paired
ratios. We cannot conclude that the later build improves overall throughput.
The reduction in managed bytes on both library modes was more consistent.

## Look at individual workloads

Here are the original-size requests at concurrency one using source
generation on .NET 11. The two middle columns are medians per build.
The last column is the median of the four paired rate changes.

| Workload | Managed B/request before → after | Requests/s before → after | Paired change in rate |
| --- | ---: | ---: | ---: |
| MVC POST, 256 lines | 95,284.5 → 91,372.5 | 2,411.55 → 2,165.80 | −10.27% |
| MVC POST, 1 MiB | 2,495,746.5 → 2,492,323 | 112.55 → 101.20 | −10.98% |
| MVC POST, 10 MiB | 25,637,133 → 25,634,548 | 9.25 → 8.40 | −9.14% |
| CoreWCF SOAP 1.1, 1 MiB | 10,104,731.5 → 9,919,575.5 | 89.50 → 82.00 | −6.61% |
| TEFCA ITI-80, SOAP 1.2 | 836,899 → 825,846 | 1,426.85 → 962.75 | −32.53% |

The three MVC POSTs and the large SOAP order were slower in all four
rounds. The TEFCA result was particularly sensitive to order. When the
later host ran first, its ITI-80 rate was 64.20% and 62.69% lower.
When it ran second the drops were 0.37% and 2.38%. Treat the magnitude
as uncertain. The individual [paired changes](changes.csv) also flag
higher allocations in every round for two .NET 11 Carequality XUA
exchanges, ITI-38 and ITI-55. See the [adapter-only comparison](../swap/README.md)
for the effects of the SOAP reader changes within the combined project.

This repeat compares whole applications, including a dependency update.
It cannot assign a slowdown to an individual change. The [medians](medians.csv)
include the native controls, p95, p99 and collections. The [collector](measure.py)
and [verifier](verify.py) check file identities, successful preflights, run order,
serializer, request counts and available payload lengths. See the
[reproduction notes](../method.md#reversing-the-p7p12-and-task-host-order)
for the limits of the historical assembly records.
