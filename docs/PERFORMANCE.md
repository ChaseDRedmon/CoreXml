# Performance baseline (provisional)

Command: dotnet run --project benchmarks/System.Text.Xml.Benchmarks -c Release --no-build -- 100000

Environment: SDK10.0.300, .NET10.0.8, CachyOS Linux x64, AMD Ryzen9 5900X, frequency boost enabled.
Five sequential rounds per operation after 1,000 warmups; median elapsed-time sample shown.
No CPU affinity/frequency isolation or concurrent-load control. GC.GetAllocatedBytesForCurrentThread
excludes allocations on other threads. This is a small reproducible probe, not a release benchmark suite.

Initial cf44593 local run:

| Path | ns/op | B/op |
|---|---:|---:|
| Reflection serialize | 1,319.5 | 15,112.0 |
| Generated serialize | 1,322.5 | 15,112.0 |
| BCL XmlSerializer serialize | 1,501.3 | 15,872.0 |
| Reflection deserialize | 1,869.4 | 11,495.7 |
| Generated deserialize | 1,818.9 | 11,495.7 |
| BCL XmlSerializer deserialize | 3,507.3 | 13,824.0 |

Cold reflection serialization observed 11.626ms (includes JIT); generated 0.463ms ran AFTER it and
was partially pre-JITed. Those cold values are NOT comparable source-generation speedup evidence.
A shorter 10k-iteration run had substantially different timings due to warmup/tiering/noise.
Wire shapes and output declarations/namespaces differ from the BCL serializer. Do not generalize
these numbers to arbitrary models, XML processors, STJ JSON, machines or runtime versions.

## Checkpoint2 reader-guard probe

Same command/environment, no controlled before/after experiment:
reflection/generated serialize **1337.0 / 1280.2ns**, BCL1464.3ns;
reflection/generated deserialize **1946.4 / 1827.6ns**, BCL3329.3ns.
Allocations remained **15112B/op write**, **11495.7B/op read** for both library paths;
BCL15872B /13824B. Valid element guard checks do not materialize a document or per-node buffers.
These noisy samples do not establish a speedup or prove absence of a regression.

## Optimizations present

- Per-options ConcurrentDictionary<Type, Lazy<XmlTypeInfo>> caches exactly-once contract construction.
- Static GetOrAdd factory plus explicit state avoids allocating an instance factory delegate on cache hits.
- Frozen options and immutable metadata; operation-local cycle and seen-member state.
- Expanded-name member maps; no repeated linear property search during reads.
- Collection-shape cache; reflection discovery not repeated per collection.
- Generated typed getters/setters/constructors, with thread-safe Lazy metadata publication.
- Direct XmlReader/XmlWriter stream traversal; no intermediate DOM for serializer operations.

## Still needed

Actual CPU/allocation profiles across realistic payloads; single-value/object/list/small/large/Unicode matrices;
fair equivalent-wire-shape comparison; process-isolated cold starts; regression CI with controlled hardware;
generated direct writer handlers; scalar span formatting; pooled buffers; segmented UTF-8 read/write;
reflection-free collection metadata; NativeAOT publish/run. These remain open in issues #5/#6.
