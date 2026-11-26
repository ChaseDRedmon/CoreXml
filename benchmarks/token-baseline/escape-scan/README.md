# Direct UTF-8 writer escape scan (#9)

`Probe.cs` is a standalone, fixed-count comparison, not the calibrated token-baseline gate. Its header gives the offline DLL-reference recipe and predeclared target. Use the same optimized probe source, runtime, fixtures and reusable sink on each side. Check the independently specified wire bytes before and after timing. Report the median of three process medians; allocations are warmed current-thread managed bytes, not startup costs.

A local comparison used shipping baseline `c00801b` and an unmerged `SearchValues<char>` candidate (`b288125`). Each process used 1,000 warmups and 15 batches of 512 documents, .NET 10.0.8. The candidate kept validation and byte writes unchanged and used `IndexOfAny` to locate the next escape. All six exact-wire checks passed on both sides. The table records ns/document; it does not establish general throughput.

| Fixture | Baseline | Candidate | Warmed B/document (both) |
|---|---:|---:|---:|
| Free text | 38,361 | 43,718 | 296 |
| Free attribute | 39,052 | 41,305 | 408 |
| Sparse text | 49,427 | 50,142 | 296 |
| Sparse attribute | 43,355 | 50,245 | 408 |
| Dense text | 74,784 | 70,666 | 296 |
| Dense attribute | 81,833 | 93,425 | 408 |

**Decision: retain the shipping scalar loop.** These fixed-count measurements did not demonstrate the required free/sparse improvement and dense ceiling. They are not proof that vectorized search is always slower. They cover neither namespace-buffered attributes, cold initialization, package consumption nor AOT.
