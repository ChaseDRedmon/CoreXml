# UTF-8 token reader scalar appends (#9)

`Probe.cs` checks the expected tokens and consumed input before measuring fresh readers over the same bytes. It compares the scalar-to-string append in `1e05a42` with direct UTF-16 appends in `04e16b0`. Both assemblies were built in Release; the same optimized standalone probe ran on .NET 10.0.8. Each entry is the median of three fresh-process medians, alternating sides. Per process: seven warmup batches, then nine measured batches of 64 documents.

| Fixture | Before B/document | After B/document | Before ns/document | After ns/document |
|---|---:|---:|---:|---:|
| ASCII | 124,464 | 26,112 | 107,328 | 89,557 |
| BMP | 124,464 | 26,112 | 130,511 | 111,456 |
| Supplementary | 181,880 | 50,760 | 151,216 | 164,440 |
| Mixed lexical | 126,544 | 19,656 | 141,297 | 133,200 |

The BMP and supplementary cases exceeded the predeclared 25% allocation reduction, with no increase on ASCII. The supplementary-only fixture took longer in this run despite allocating less. These are warmed current-thread managed allocations for complete single-feed documents, not a throughput guarantee, a calibrated performance gate, or a claim about all transports or runtimes.
