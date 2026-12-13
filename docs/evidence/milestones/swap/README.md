# Holding the HTTP host constant

The matched experiment changes only `System.Text.Xml.CoreWCF.dll` within each target. Its three values per cell run from the combined milestone adapter `fc8ac49` through corrected attribute reuse `e3d4525` to the selected numeric implementation `455eb8b`. All runs use the original P7/P12 inputs and retain application quotas.

We tested the 12 SOAP workloads plus 16 other healthcare workloads as controls. Both runtimes ran each of the six adapter orders once. Across the 72 suite processes, the [3,024 observations](trials.csv) include native, reflection and source generation. The startup checks confirmed the loaded assemblies in separate processes. See the [receipts](receipts.json) and [method](../method.md).

Each summary row reports the geometric mean of the per-workload median ratios, expressed as a percentage change. Lower B/request and higher req/s are favorable. Native SOAP and non-SOAP measurements give a sense of background variation. The managed allocation counter covers both client and server work. This comparison has no standalone MVC order suite.

## .NET 11.0.1

| Scope | Mode | Cases | Δ B/request | Δ req/s |
| --- | --- | ---: | ---: | ---: |
| SOAP | Native | 12 | -0.02% | +1.91% |
| SOAP | Reflection | 12 | +0.06% | -3.88% |
| SOAP | Source generation | 12 | -3.75% | -1.24% |
| Non-SOAP control | Native | 16 | +0.06% | +0.30% |
| Non-SOAP control | Reflection | 16 | -0.03% | -3.34% |
| Non-SOAP control | Source generation | 16 | -0.01% | -1.11% |

The following tables show the median across six trials for each metric. The percentages compare the selected reader to the combined adapter. Counts compare those two readers within each repetition. They indicate the direction of the six results. [Changes by step](changes.csv) also include the median paired differences. [Medians and ranges](medians.csv) include latency and collections.

### Source generation on .NET 11.0.1

| Pipeline | Operation | B/request | Requests/s | Δ B | Lower B | Δ rate | Faster |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreWCF | `flat` SOAP ×1 | 14,739 → 14,716.5 → 14,650 | 14,454.1 → 14,589.6 → 14,349.5 | -0.60% | 5/6 | -0.72% | 3/6 |
| CoreWCF | `flat` SOAP ×4 | 14,771 → 14,765.5 → 14,726 | 47,669.8 → 46,602.8 → 47,065.3 | -0.30% | 6/6 | -1.27% | 4/6 |
| CoreWCF | `order-10` SOAP ×1 | 22,072 → 22,064.5 → 21,514 | 10,194.6 → 9,007.5 → 9,701.8 | -2.53% | 6/6 | -4.83% | 1/6 |
| CoreWCF | `order-1mb` SOAP ×1 | 10,301,719 → 10,325,783 → 9,955,254.5 | 85.2 → 85.8 → 81.8 | -3.36% | 6/6 | -3.99% | 2/6 |
| CoreWCF | `order-256` SOAP ×1 | 201,200.5 → 201,900 → 188,292.5 | 2,027.2 → 1,727.5 → 1,953.2 | -6.42% | 6/6 | -3.65% | 2/6 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 42,348.5 → 38,736.5 → 38,520 | 1,207.8 → 1,174.3 → 1,200.5 | -9.04% | 6/6 | -0.60% | 4/6 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 565,791.5 → 562,416 → 562,453.5 | 1,450.0 → 1,443.0 → 1,473.0 | -0.59% | 5/6 | +1.58% | 4/6 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 47,110.5 → 41,796 → 41,818.5 | 4,371.9 → 4,342.8 → 4,472.9 | -11.23% | 6/6 | +2.31% | 3/6 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 22,103.5 → 21,199.5 → 21,376.5 | 1,144.7 → 1,121.6 → 1,166.8 | -3.29% | 6/6 | +1.93% | 3/6 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 544,966 → 544,977 → 545,113 | 2,311.7 → 2,346.6 → 2,279.2 | +0.03% | 3/6 | -1.41% | 2/6 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 27,243 → 25,419.5 → 25,247 | 4,761.1 → 4,344.4 → 4,638.9 | -7.33% | 6/6 | -2.57% | 2/6 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 832,549.5 → 828,373 → 837,240 | 1,366.0 → 1,328.0 → 1,347.4 | +0.56% | 3/6 | -1.37% | 1/6 |

### Reflection on .NET 11.0.1

| Pipeline | Operation | B/request | Requests/s | Δ B | Lower B | Δ rate | Faster |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreWCF | `flat` SOAP ×1 | 14,876.5 → 14,870.5 → 14,856.5 | 5,870.1 → 5,953.3 → 5,840.3 | -0.13% | 5/6 | -0.51% | 3/6 |
| CoreWCF | `flat` SOAP ×4 | 14,914.5 → 14,895 → 14,909 | 23,970.0 → 23,604.1 → 24,160.0 | -0.04% | 3/6 | +0.79% | 3/6 |
| CoreWCF | `order-10` SOAP ×1 | 22,614 → 22,608.5 → 22,591.5 | 5,433.7 → 5,616.9 → 5,415.4 | -0.10% | 4/6 | -0.34% | 4/6 |
| CoreWCF | `order-1mb` SOAP ×1 | 10,551,815 → 10,598,688 → 10,674,206.5 | 34.0 → 34.1 → 34.2 | +1.16% | 2/6 | +0.44% | 3/6 |
| CoreWCF | `order-256` SOAP ×1 | 212,379.5 → 211,852.5 → 212,169 | 1,230.3 → 1,239.5 → 1,241.7 | -0.10% | 3/6 | +0.92% | 4/6 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 38,649.5 → 39,414 → 38,512 | 1,024.4 → 1,007.7 → 1,057.0 | -0.36% | 5/6 | +3.18% | 5/6 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 562,613.5 → 562,628 → 561,414 | 1,383.0 → 1,372.5 → 1,394.0 | -0.21% | 3/6 | +0.80% | 4/6 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 42,132.5 → 42,140 → 42,129 | 3,285.3 → 3,209.4 → 3,238.6 | -0.01% | 3/6 | -1.42% | 2/6 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 21,467.5 → 21,407 → 21,331.5 | 884.6 → 769.4 → 765.2 | -0.63% | 5/6 | -13.50% | 2/6 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 545,061.5 → 544,201.5 → 545,096 | 2,154.8 → 2,115.2 → 2,143.4 | +0.01% | 3/6 | -0.53% | 2/6 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 25,579.5 → 25,630.5 → 25,750 | 3,729.2 → 3,747.1 → 3,757.0 | +0.67% | 1/6 | +0.74% | 4/6 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 829,948 → 821,443 → 833,478.5 | 1,303.1 → 855.6 → 900.7 | +0.43% | 3/6 | -30.88% | 2/6 |

### Native on .NET 11.0.1

| Pipeline | Operation | B/request | Requests/s | Δ B | Lower B | Δ rate | Faster |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreWCF | `flat` SOAP ×1 | 18,605.5 → 18,623.5 → 18,615.5 | 5,709.9 → 5,566.4 → 5,782.2 | +0.05% | 2/6 | +1.27% | 4/6 |
| CoreWCF | `flat` SOAP ×4 | 18,699 → 18,675.5 → 18,677 | 20,618.1 → 18,541.5 → 21,469.2 | -0.12% | 3/6 | +4.13% | 3/6 |
| CoreWCF | `order-10` SOAP ×1 | 25,411.5 → 25,439.5 → 25,457.5 | 4,222.8 → 4,006.7 → 4,277.6 | +0.18% | 2/6 | +1.30% | 2/6 |
| CoreWCF | `order-1mb` SOAP ×1 | 10,171,217.5 → 10,180,106 → 10,181,290 | 26.0 → 26.8 → 33.4 | +0.10% | 3/6 | +28.27% | 5/6 |
| CoreWCF | `order-256` SOAP ×1 | 206,291 → 205,852.5 → 205,539.5 | 487.6 → 492.4 → 431.8 | -0.36% | 2/6 | -11.44% | 1/6 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 116,172.5 → 116,473.5 → 116,512.5 | 459.9 → 452.6 → 460.2 | +0.29% | 2/6 | +0.08% | 4/6 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 640,385.5 → 640,444.5 → 640,574 | 1,152.3 → 1,157.5 → 1,164.2 | +0.03% | 1/6 | +1.04% | 4/6 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 116,572.5 → 116,634 → 116,595.5 | 2,301.7 → 2,278.8 → 2,291.8 | +0.02% | 2/6 | -0.43% | 3/6 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 34,443.5 → 34,376 → 34,354.5 | 656.8 → 652.4 → 637.5 | -0.26% | 5/6 | -2.93% | 1/6 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 558,244 → 558,201.5 → 557,345.5 | 1,845.7 → 1,905.1 → 1,857.3 | -0.16% | 5/6 | +0.63% | 3/6 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 34,765 → 34,778.5 → 34,843 | 3,019.0 → 3,153.5 → 3,178.8 | +0.22% | 2/6 | +5.29% | 4/6 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 2,202,731.5 → 2,208,889 → 2,197,330.5 | 381.1 → 406.1 → 380.4 | -0.25% | 4/6 | -0.18% | 4/6 |

## .NET 10.0.8

| Scope | Mode | Cases | Δ B/request | Δ req/s |
| --- | --- | ---: | ---: | ---: |
| SOAP | Native | 12 | +0.19% | +1.25% |
| SOAP | Reflection | 12 | -0.29% | +0.81% |
| SOAP | Source generation | 12 | -3.79% | +0.37% |
| Non-SOAP control | Native | 16 | +0.15% | -0.06% |
| Non-SOAP control | Reflection | 16 | +0.22% | +0.05% |
| Non-SOAP control | Source generation | 16 | +0.80% | +0.18% |

The following tables show the median across six trials for each metric. The percentages compare the selected reader to the combined adapter. Counts compare those two readers within each repetition. They indicate the direction of the six results. [Changes by step](changes.csv) also include the median paired differences. [Medians and ranges](medians.csv) include latency and collections.

### Source generation on .NET 10.0.8

| Pipeline | Operation | B/request | Requests/s | Δ B | Lower B | Δ rate | Faster |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreWCF | `flat` SOAP ×1 | 14,753.5 → 14,754.5 → 14,646 | 17,360.8 → 18,744.0 → 17,598.0 | -0.73% | 6/6 | +1.37% | 4/6 |
| CoreWCF | `flat` SOAP ×4 | 14,816.5 → 14,856 → 14,733 | 56,345.1 → 57,987.4 → 53,966.8 | -0.56% | 4/6 | -4.22% | 1/6 |
| CoreWCF | `order-10` SOAP ×1 | 22,182.5 → 22,068.5 → 21,512 | 13,536.5 → 14,084.0 → 12,752.4 | -3.02% | 6/6 | -5.79% | 1/6 |
| CoreWCF | `order-1mb` SOAP ×1 | 10,069,808 → 10,176,590 → 9,670,769.5 | 83.2 → 82.2 → 80.8 | -3.96% | 6/6 | -3.00% | 2/6 |
| CoreWCF | `order-256` SOAP ×1 | 202,226.5 → 203,849.5 → 190,429 | 2,001.2 → 1,990.1 → 1,868.5 | -5.83% | 6/6 | -6.63% | 0/6 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 42,253.5 → 38,180 → 38,121 | 1,192.2 → 1,201.5 → 1,213.3 | -9.78% | 6/6 | +1.77% | 4/6 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 566,914.5 → 563,524.5 → 564,887.5 | 1,418.7 → 1,469.9 → 1,498.8 | -0.36% | 5/6 | +5.65% | 4/6 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 47,100.5 → 41,765 → 41,799.5 | 4,322.6 → 4,338.6 → 4,348.9 | -11.25% | 6/6 | +0.61% | 3/6 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 21,785.5 → 21,138 → 21,130 | 1,172.0 → 1,265.5 → 1,275.2 | -3.01% | 5/6 | +8.80% | 3/6 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 545,773 → 546,576 → 547,463.5 | 2,313.5 → 2,323.4 → 2,378.8 | +0.31% | 3/6 | +2.82% | 3/6 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 27,438 → 25,524 → 25,576.5 | 5,180.9 → 5,053.9 → 5,234.8 | -6.78% | 6/6 | +1.04% | 2/6 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 834,438 → 835,928 → 838,117.5 | 1,403.8 → 1,302.5 → 1,448.4 | +0.44% | 3/6 | +3.17% | 3/6 |

### Reflection on .NET 10.0.8

| Pipeline | Operation | B/request | Requests/s | Δ B | Lower B | Δ rate | Faster |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreWCF | `flat` SOAP ×1 | 14,894.5 → 14,856 → 14,986 | 7,499.1 → 7,540.9 → 7,286.4 | +0.61% | 1/6 | -2.84% | 2/6 |
| CoreWCF | `flat` SOAP ×4 | 14,920.5 → 14,919 → 14,907 | 29,566.8 → 30,747.0 → 29,388.8 | -0.09% | 5/6 | -0.60% | 3/6 |
| CoreWCF | `order-10` SOAP ×1 | 22,864 → 22,575 → 22,610 | 6,389.4 → 6,962.4 → 6,337.6 | -1.11% | 3/6 | -0.81% | 4/6 |
| CoreWCF | `order-1mb` SOAP ×1 | 10,407,909.5 → 10,307,833 → 10,262,822 | 50.7 → 64.5 → 54.9 | -1.39% | 6/6 | +8.19% | 3/6 |
| CoreWCF | `order-256` SOAP ×1 | 211,568 → 212,135.5 → 211,507.5 | 1,223.7 → 1,079.0 → 1,205.9 | -0.03% | 3/6 | -1.45% | 4/6 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 39,151.5 → 39,210.5 → 38,610 | 1,072.8 → 1,047.4 → 1,070.5 | -1.38% | 4/6 | -0.22% | 2/6 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 566,566.5 → 563,820.5 → 562,843 | 1,353.4 → 1,372.5 → 1,371.2 | -0.66% | 6/6 | +1.31% | 4/6 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 42,130.5 → 42,126 → 42,117 | 3,266.8 → 3,252.5 → 3,235.7 | -0.03% | 4/6 | -0.95% | 3/6 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 21,268 → 21,203.5 → 21,225 | 1,106.1 → 1,078.1 → 1,125.5 | -0.20% | 4/6 | +1.75% | 3/6 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 544,948 → 544,914 → 544,937 | 2,246.3 → 2,275.4 → 2,220.1 | -0.00% | 3/6 | -1.17% | 2/6 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 25,782 → 25,649 → 25,739 | 4,261.6 → 4,179.4 → 4,512.4 | -0.17% | 4/6 | +5.89% | 3/6 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 827,275 → 838,857 → 835,622 | 1,328.5 → 1,045.2 → 1,343.3 | +1.01% | 3/6 | +1.12% | 3/6 |

### Native on .NET 10.0.8

| Pipeline | Operation | B/request | Requests/s | Δ B | Lower B | Δ rate | Faster |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| CoreWCF | `flat` SOAP ×1 | 18,670.5 → 18,647.5 → 18,685.5 | 5,585.9 → 5,581.1 → 5,681.2 | +0.08% | 2/6 | +1.71% | 3/6 |
| CoreWCF | `flat` SOAP ×4 | 18,767 → 18,705 → 18,721.5 | 19,466.6 → 19,383.2 → 19,034.6 | -0.24% | 5/6 | -2.22% | 2/6 |
| CoreWCF | `order-10` SOAP ×1 | 25,479 → 25,483.5 → 25,463 | 4,138.6 → 4,007.8 → 3,896.0 | -0.06% | 3/6 | -5.86% | 1/6 |
| CoreWCF | `order-1mb` SOAP ×1 | 9,984,116.5 → 10,064,965 → 10,088,984.5 | 41.5 → 53.4 → 44.4 | +1.05% | 1/6 | +6.86% | 3/6 |
| CoreWCF | `order-256` SOAP ×1 | 205,398 → 205,427.5 → 209,112.5 | 620.5 → 610.4 → 601.6 | +1.81% | 1/6 | -3.05% | 2/6 |
| Carequality CoreWCF | `xua-iti38-50` SOAP12 ×1 | 116,169.5 → 116,162 → 116,182 | 538.1 → 548.5 → 534.0 | +0.01% | 2/6 | -0.78% | 2/6 |
| Carequality CoreWCF | `xua-iti39-ccda250k` SOAP12 ×1 | 643,834 → 644,278.5 → 644,358 | 1,189.3 → 1,174.1 → 1,162.1 | +0.08% | 3/6 | -2.29% | 3/6 |
| Carequality CoreWCF | `xua-iti55` SOAP12 ×1 | 116,598 → 116,581.5 → 116,567.5 | 2,402.0 → 2,413.9 → 2,445.9 | -0.03% | 3/6 | +1.83% | 4/6 |
| TEFCA CoreWCF | `iti38-50` SOAP12 ×1 | 34,144.5 → 34,173 → 34,184 | 826.8 → 790.2 → 868.9 | +0.12% | 2/6 | +5.10% | 3/6 |
| TEFCA CoreWCF | `iti39-250k` SOAP12 ×1 | 559,817.5 → 558,085.5 → 558,073.5 | 1,946.5 → 1,975.3 → 1,954.8 | -0.31% | 4/6 | +0.42% | 3/6 |
| TEFCA CoreWCF | `iti55-pd` SOAP12 ×1 | 34,872 → 34,885.5 → 34,811.5 | 3,251.0 → 3,478.8 → 3,410.8 | -0.17% | 6/6 | +4.92% | 5/6 |
| TEFCA CoreWCF | `iti80-250k` SOAP12 ×1 | 2,203,361.5 → 2,205,318.5 → 2,203,773.5 | 418.2 → 378.0 → 458.1 | +0.02% | 3/6 | +9.52% | 3/6 |
