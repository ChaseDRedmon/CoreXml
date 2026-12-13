# Does a short warmup change the TEFCA SOAP result?

Yes, in this experiment. With 2,048 warmup requests, generated ITI-38
handled more requests per second and had lower p95 and p99 latency
in **all six pairs**. Reflection also improved in all six pairs.
The native results varied in both directions. The original three
measurements remain in the [project results](../../../../../README.md#kestrel-aspnet-core-and-corewcf-soap).

We followed up because the 50-result **SOAP 1.2** query had a
generated median of 713.7 requests/s in the [updated .NET 11 run](../http/medians.csv),
below 1,173.0 with native XML. The generated trials ranged from 486.8 to
1,281.5 requests/s. Each measured only 200 requests, taking as little
as 0.16 seconds. A repeat with the same host and 50 warmups reached
a median of 1,302.45 requests/s, but one run still dropped to 717.7.
This is a sensitive workload even without changing the build.

## Holding the driver constant

We compared the unmodified host with two copies of the same diagnostic
host. Only the diagnostic host's benchmark DLL differs from the original
28 DLLs. It reads a warmup count before calling the existing measurement
helper. Both copies ran with the original runtime settings. All processes
used the same serializer and CoreWCF assemblies. The original and short
arms have 50 warmups. The long arm has 2,048. The request count, data,
order of serializers and concurrency of one were unchanged.

The table shows medians from six fresh .NET 11.0.1 processes per arm and
the observed throughput range. Each process ran the full healthcare
suite with all verification checks. See the [individual trials](trials.csv),
[summary](summary.csv) and [identities and run order](sessions.json).

| Serializer | Driver | Requests/s | Range | B/request | p95 ms | p99 ms |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Generated | Original | 1,302.45 | 717.7–1,341.4 | 21,625.5 | 0.894 | 1.206 |
| Generated | Short | 1,306.20 | 487.7–1,355.4 | 21,709 | 0.910 | 1.092 |
| Generated | Long | 2,496.90 | 2,363.5–2,522.3 | 21,198.5 | 0.470 | 0.575 |
| Reflection | Original | 634.95 | 618.4–673.9 | 60,451.5 | 1.820 | 2.065 |
| Reflection | Short | 639.05 | 615.4–659.8 | 60,831 | 1.763 | 1.955 |
| Reflection | Long | 1,165.80 | 1,151.1–1,204.9 | 60,070.5 | 0.998 | 1.101 |
| Native | Original | 1,152.70 | 1,141.6–1,175.9 | 35,033 | 1.018 | 1.198 |
| Native | Short | 1,136.70 | 1,106.2–1,167.8 | 35,058.5 | 1.060 | 1.285 |
| Native | Long | 1,155.10 | 700.6–1,519.8 | 34,983 | 1.054 | 1.125 |

Relative to the diagnostic driver with 50 warmups, the median of the
[six within-round changes](paired.csv) was **+89.55% in rate, −2.26%
in B/request and −48.68% in p95** for generated code. For reflection
those changes were +83.05%, −0.74% and −43.36%. The native rate changed
by +2.89% at the median, with one drop of 39.1% and another trial up 30.6%.

All six permutations of the three arms ran once. The driver runs
native, reflection and generated in that order in every process.
Extending the warmup also gives the server, client and earlier modes
more time to run. That can affect socket reuse, thread scheduling and
code optimization. The [collector](measure.py) and [verifier](verify.py)
check 1,242 rows and 196,614 measured requests across the full suites.
This one SOAP case contributes 54 rows and 10,800 measured requests.

## Did the result depend on tiered compilation?

The large rate change appeared again when tiered compilation was
enabled. With tiering disabled, the difference for generated code
shrank to −0.52%. This supports a warmup effect involving runtime
optimization. It does not identify the cost of an individual method
or establish that runtime async causes the difference.

The [second study](control/summary.csv) compared the same short and long
diagnostic hosts in 16 new untraced processes. Four rounds balanced
all four combinations of warmup and tiering. Each combination ran
once in each position. We held the other runtime settings fixed.
The counts below are medians of four trials. Each percentage is the
median of four changes within a round.

| Tiering | Serializer | Short → long requests/s | Rate | Short → long B/request | Bytes | p95 change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| On | Generated | 1,314.10 → 2,448.85 | +88.20% | 21,321.5 → 21,199.5 | −0.54% | −46.30% |
| On | Reflection | 638.85 → 1,173.45 | +83.48% | 60,852 → 60,055 | −1.28% | −45.09% |
| On | Native | 1,107.35 → 1,316.90 | +15.56% | 35,049 → 35,063.5 | +0.19% | −5.99% |
| Off | Generated | 1,430.80 → 1,413.45 | −0.52% | 21,210 → 22,119.5 | +4.56% | +0.24% |
| Off | Reflection | 669.05 → 676.80 | +1.02% | 60,275.5 → 60,571 | +0.71% | −1.56% |
| Off | Native | 1,137.65 → 1,121.10 | −2.64% | 34,999 → 35,338 | +1.19% | +1.61% |

### What loaded during the measured intervals?

We traced eight separate launches, twice per combination. The [event
reader](ReadEvents/Program.cs) uses markers to separate warmup, the
gap with forced collections and the 200 measured requests. The
[72 intervals](control/events.csv) cover three phases for three
serializers in each process. We kept the traced processes out of the
timing comparisons above. Each count below sums six intervals for the
indicated phase across all three modes and both traces.

| Tiering | Warmups | Tier 1 loads during warmup | During gap | During measurement | Library and adapter during measurement | Worker adjustments during measurement |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| On | 50 | 214 | 2 | 1,651 | 140 | 7 |
| On | 2,048 | 8,494 | 2 | 181 | 0 | 4 |
| Off | 50 | 0 | 0 | 0 | 0 | 5 |
| Off | 2,048 | 0 | 0 | 0 | 0 | 2 |

The generated mode alone had **285 and 248** optimized Tier 1 loads
during the short measured intervals. With longer warmup it had **zero
in both**. One and two loads respectively in the short runs were
in `System.Text.Xml` and `System.Text.Xml.CoreWCF` combined. The
`System.Text.Xml.Healthcare.Contracts` assembly had 66 and 12.
The reader groups by assembly, so we cannot separate generated
serializer code from other contract code. The counts also include
background work and the rest of the HTTP stack. No trace lost events. No GC started in any of
the 24 measurement windows, while all eight processes recorded the
expected forced collections in the gaps.

[Runtime tiering](https://learn.microsoft.com/dotnet/core/runtime-config/compilation#tiered-compilation)
also affects dynamic profile-guided optimization. Changing tiering
alters compilation and execution throughout the process. The [full
suite records](control/trials.csv) retain the raw controls. See [how to
repeat the study](../../method.md#checking-runtime-activity) and
[check the event windows](verify-events.py).
