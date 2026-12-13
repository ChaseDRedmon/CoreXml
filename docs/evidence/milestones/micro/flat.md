# Flat XML and borrowed streams

Each cell shows **mean ns/op / managed B/op** for the 69-byte document. All columns use BenchmarkDotNet `DefaultJob`. P4 is the [published .NET 10.0.8 run](../../p4-r3-defaultjob-summary.csv) with SDK 10.0.300. See [job receipts](runs.csv) for the fresh runs and engine versions. The .NET 11 measurements use the benchmark project changes from #651 on the earlier product revisions.

All [128 original](default.csv) and [32 streaming](../stream/serializer/default.csv) observations retained at least 12 samples with a coefficient of variation at or below 5%. No calibrated case needed a repeat. The .NET 10 combined native borrowed read includes a changed EOF check. The [numeric comparisons](history.csv) omit the affected deltas. The [final comparison](../stream/serializer/changes.csv) uses the same driver on the combined and streaming revisions.

## .NET 11.0.1

| Operation | Mode | Before #584 | At #587 | After P7/P12 | Combined | Streaming reads |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Write to `byte[]` | Native | 591.2 / 8,296 | 572.8 / 8,296 | 577.9 / 8,296 | 581.7 / 8,296 | 582.6 / 8,296 |
| Write to `byte[]` | Reflection | 177.9 / 96 | 167.0 / 96 | 170.9 / 96 | 172.3 / 96 | 159.1 / 96 |
| Write to `byte[]` | Metadata | 220.4 / 144 | 211.0 / 144 | 220.1 / 144 | 204.5 / 144 | 200.4 / 144 |
| Write to `byte[]` | Source generation | 78.0 / 96 | 83.0 / 96 | 79.1 / 96 | 78.5 / 96 | 80.0 / 96 |
| Write to borrowed `Stream` | Native | 588.5 / 7,856 | 576.4 / 7,856 | 571.5 / 7,856 | 567.0 / 7,856 | 570.8 / 7,856 |
| Write to borrowed `Stream` | Reflection | 179.6 / 0 | 173.6 / 0 | 194.0 / 0 | 177.3 / 0 | 171.6 / 0 |
| Write to borrowed `Stream` | Metadata | 921.2 / 952 | 939.7 / 952 | 935.0 / 952 | 912.8 / 904 | 902.0 / 904 |
| Write to borrowed `Stream` | Source generation | 81.3 / 0 | 82.1 / 0 | 80.8 / 0 | 80.8 / 0 | 81.3 / 0 |
| Read from `byte[]` | Native | 1,480.3 / 4,376 | 1,514.5 / 4,376 | 1,506.5 / 4,376 | 1,568.7 / 4,376 | 1,512.1 / 4,376 |
| Read from `byte[]` | Reflection | 322.6 / 72 | 339.0 / 72 | 336.6 / 72 | 321.0 / 72 | 323.6 / 72 |
| Read from `byte[]` | Metadata | 2,209.5 / 2,920 | 2,177.9 / 2,920 | 2,183.5 / 2,920 | 2,206.0 / 2,856 | 2,125.3 / 2,856 |
| Read from `byte[]` | Source generation | 276.7 / 72 | 263.8 / 72 | 281.9 / 72 | 265.0 / 72 | 283.3 / 72 |
| Read from borrowed `Stream` | Native | 1,507.6 / 4,288 | 1,560.4 / 4,288 | 1,542.3 / 4,288 | 1,494.7 / 4,288 | 1,546.2 / 4,288 |
| Read from borrowed `Stream` | Reflection | 337.7 / 72 | 332.0 / 72 | 339.4 / 72 | 333.5 / 72 | 343.7 / 72 |
| Read from borrowed `Stream` | Metadata | 5,425.6 / 17,624 | 5,578.7 / 17,624 | 5,564.1 / 17,624 | 5,423.9 / 17,560 | 5,345.6 / 17,560 |
| Read from borrowed `Stream` | Source generation | 303.0 / 72 | 286.3 / 72 | 287.2 / 72 | 301.1 / 72 | 285.4 / 72 |

## .NET 10.0.8

| Operation | Mode | P4 | Before #584 | At #587 | After P7/P12 | Combined | Streaming reads |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Write to `byte[]` | Native | 618.1 / 8,296 | 669.3 / 8,296 | 619.7 / 8,296 | 608.8 / 8,296 | 647.6 / 8,296 | 610.4 / 8,296 |
| Write to `byte[]` | Reflection | 1,211.0 / 1,264 | 157.5 / 96 | 182.7 / 96 | 193.9 / 96 | 168.7 / 96 | 157.8 / 96 |
| Write to `byte[]` | Metadata | 1,142.7 / 1,264 | 225.4 / 144 | 204.4 / 144 | 209.7 / 144 | 202.8 / 144 | 192.8 / 144 |
| Write to `byte[]` | Source generation | 76.5 / 96 | 76.9 / 96 | 78.8 / 96 | 76.3 / 96 | 76.5 / 96 | 87.0 / 96 |
| Write to borrowed `Stream` | Native | 599.5 / 7,856 | 618.2 / 7,856 | 575.7 / 7,856 | 594.3 / 7,856 | 633.5 / 7,856 | 591.4 / 7,856 |
| Write to borrowed `Stream` | Reflection | 1,198.3 / 872 | 168.8 / 0 | 163.8 / 0 | 159.0 / 0 | 147.4 / 0 | 153.6 / 0 |
| Write to borrowed `Stream` | Metadata | 1,178.2 / 872 | 922.8 / 952 | 891.7 / 952 | 885.3 / 952 | 894.7 / 904 | 924.4 / 904 |
| Write to borrowed `Stream` | Source generation | 78.8 / 0 | 75.8 / 0 | 75.8 / 0 | 75.8 / 0 | 78.6 / 0 | 75.5 / 0 |
| Read from `byte[]` | Native | 1,490.4 / 4,368 | 1,579.8 / 4,368 | 1,472.1 / 4,368 | 1,471.7 / 4,368 | 1,538.1 / 4,368 | 1,539.0 / 4,368 |
| Read from `byte[]` | Reflection | 3,143.0 / 5,792 | 322.3 / 72 | 313.9 / 72 | 322.3 / 72 | 318.8 / 72 | 312.1 / 72 |
| Read from `byte[]` | Metadata | 3,075.0 / 5,792 | 2,214.5 / 2,920 | 2,180.1 / 2,920 | 2,137.8 / 2,920 | 2,148.7 / 2,856 | 2,092.7 / 2,856 |
| Read from `byte[]` | Source generation | 314.1 / 384 | 279.1 / 72 | 276.9 / 72 | 275.2 / 72 | 270.4 / 72 | 269.9 / 72 |
| Read from borrowed `Stream` | Native | 1,581.0 / 4,280 | 1,591.8 / 4,280 | 1,494.3 / 4,280 | 1,496.1 / 4,280 | 1,482.2 / 4,280 | 1,592.1 / 4,280 |
| Read from borrowed `Stream` | Reflection | 6,342.1 / 17,624 | 326.4 / 72 | 296.7 / 72 | 346.2 / 72 | 333.1 / 72 | 329.8 / 72 |
| Read from borrowed `Stream` | Metadata | 6,421.0 / 17,624 | 7,059.4 / 17,640 | 6,959.2 / 17,640 | 6,880.6 / 17,640 | 6,617.9 / 17,576 | 6,790.3 / 17,576 |
| Read from borrowed `Stream` | Source generation | 6,399.1 / 17,624 | 279.7 / 72 | 291.5 / 72 | 293.0 / 72 | 289.2 / 72 | 285.0 / 72 |
