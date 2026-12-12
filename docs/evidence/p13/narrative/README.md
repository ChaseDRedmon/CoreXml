# Ordered element allocation study (#571)

An ordinary object has a string and an integer. For the snapshot case the first
member holds a narrative with 1, 16 or 256 paragraphs, each containing leading
text, an inline element with a unique ID and trailing text. Before measuring,
the probe compares buffered and segmented outputs, the namespace in scope,
the sibling value and the mixed content against LINQ to XML. The write case
uses an already captured object and allocates its UTF-8 result. The pipe case
includes a fresh `PipeReader` over an existing two-segment sequence.

## Results

Median process-wide allocated bytes per operation across six fresh processes,
rounded to the nearest byte. Each cell lists buffered read / segmented read /
buffered write with generated contracts. Reflection results and every timing
and GC count are in [data](data).

|Runtime|Input|Initial implementation (D)|Final implementation (E)|
|---|---|---:|---:|
|10.0.8|ordinary, 51 B|80 / 3,840 / 88|80 / 3,832 / 88|
|10.0.8|1, 99 B|5,552 / 5,976 / 3,600|4,944 / 5,360 / 3,600|
|10.0.8|16, 870 B|26,888 / 28,752 / 5,952|16,840 / 18,696 / 5,952|
|10.0.8|256, 13,506 B|366,853 / 391,757 / 49,408|127,176 / 152,138 / 49,408|
|11.0.1|ordinary, 51 B|80 / 3,840 / 88|80 / 3,832 / 88|
|11.0.1|1, 99 B|5,544 / 5,976 / 3,600|4,936 / 5,360 / 3,600|
|11.0.1|16, 870 B|26,880 / 28,752 / 5,952|16,832 / 18,696 / 5,952|
|11.0.1|256, 13,506 B|366,845 / 391,757 / 49,408|127,232 / 152,136 / 49,408|

The ordinary controls ran first on each candidate and separately on `f11b2b4`.
All twelve final medians match that base, including reflection (80 / 3,832 / 112).
D introduced an eight-byte cost on ordinary pipe reads. E stores the complete
qualified name without the extra offsets. The base lacks the snapshot feature,
so narrative comparisons are between two implementations of the feature.

D accumulated value-type events in a growing list. E appends to blocks of at
most 128 entries and never copies a prior event array as the snapshot grows.
For 256 paragraphs on .NET 11 that reduced generated buffered read allocation by
65.3% and segmented read allocation by 61.2%. The strings and event blocks live
as long as the snapshot. This is materialization with bounded block size.
There were no measured generation 1 or 2 collections on the final runs.
Timings are descriptive. The .NET 11 generated 256-paragraph buffered read
ranged from 483 to 1,111 µs/op. These short trials do not establish steady-state
throughput or a speed advantage for either binder.

## Reproduction

Linux x64, Ryzen 9 5900X, SDK 11.0.101, Release, workstation GC, tiered PGO,
two advertised processors, affinity CPU 6. Runs alternate which checkout goes
first in each pair. Each cell warms for half its iteration count (minimum 100),
forces collection outside the interval, then measures 6,000 / 1,200 / 160
operations for ordinary or 1 / 16 / 256 paragraphs respectively. Allocation
uses `GC.GetTotalAllocatedBytes(precise: true)`. The same probe was used for D
(`e67f9a2`) and E (`dff8934`). See each identity file for the full revisions
and tree IDs. Assembly hashes identify the builds used for each trial set.

From this folder, use `python3 -I -B summary.py` to verify probe and sample
hashes, check the 720 observations and print all 48 final cells. With clean
worktrees and fresh output paths outside the repository, run
`bash measure.sh BASE CANDIDATE OUTPUT [CPU]`. Run `bash consumer.sh OUTPUT`
separately for a package-only generated consumer, including execution after
full trimming and Native AOT on linux-x64. Its scope is one generated
document with an inherited namespace and a modified sibling.
