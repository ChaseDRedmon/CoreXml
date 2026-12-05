# P4 measurement supplement through PR327

Snapshot source: PR327 tested head `d6bad27c4eca96677d182a1dee4f277f62c75d0b`, tree `3af44f460085362d514af5eb624bb55bf8f9aabb`. Integrate this supplement only after that exact tree is accepted on main. See [the earlier accepted snapshot through PR322](PERFORMANCE-P4-PR322.md) for the original 17 matched comparisons. This supplement records subsequent measured work, not P4 completion or a controlled release baseline. Unselected experiments are distinguished from accepted changes.

Warm measurements are out-of-process BDN 0.15.8 DefaultJob, SDK10.0.300/.NET10.0.8, Ryzen9 5900X Linux x64, sequential CPU2 affinity. Tables report complete public operations, elapsed means and allocated bytes/op (not CPU-counter time or peak heap). Raw data, all controls, intervals, commands and actual child PE/generated-source identities are retained under the named local `/var/tmp/` evidence roots, not public artifact downloads. Different windows and harnesses are not a cumulative baseline comparison. Correctness preflights and Dry runs are not timings.

## Accepted matched object-layer changes

- PR323 tested `6b8affce7325a4c8e715da05f370f09aeb8d98a8` (integrated `ec376d8e0afd3cdd5c56e76ccc02b1850a9c1247`): optional scalar null omission. Measured comparator `c34a2140b3b3f4fec682433fe4d348bec6fdea5c` with identical new fixture harness; 24+24 actual. Evidence `stx-p4-null-omission-on-transient01-evidence`, final gate `stx-p4-null-omission-gate01-evidence`.
- PR324 tested `ea864123f2226b9debd393600968cc0874d333b5` (integrated `8f5926a27b205d1996f933b9ef3f53520ce6c687`): ordinary synchronous buffered QName continuation; comparator `6b8affce7325a4c8e715da05f370f09aeb8d98a8`; 20+20 actual. Evidence `stx-p4-buffered-name-continuation01-evidence`, final gate `stx-p4-buffered-name-summary-gate01-evidence`. Docs-only supplement was added after the measured component.

PR323 eligible generated Default writes (base → candidate; native uses genuine `ShouldSerialize` convention for equivalent omission and identical literal wires):

| Shape / bytes | Mean µs | B/op | Native candidate µs / B |
|---|---:|---:|---:|
| All-null /16 |1.048→0.270|2760→984|0.466 /8240|
| Mixed /75 |2.159→0.590|3512→1048|0.602 /8304|
| Present /161 |2.827→0.874|3896→1136|0.736 /8392|
| Attributed present /96 |2.411→0.817|4176→1264|0.670 /8320|
| Attributed null /33 |1.400→0.481|3432→1208|0.524 /8264|

Eligible elapsed means −65.61–74.27%, B/op −64.35–70.84%. All-null and attributed-null means lower than native in these fixtures; mixed confidence intervals overlap; other native writes faster. Controls retain allocation and mixed elapsed, native drift −1.55..+2.63%. No blanket latency or native-superiority claim.

PR324 candidate read means µs / B/op (all 15 library means −1.99–15.51% relative to its own matched comparator, unchanged B/op; native drift −2.18..+4.88%):

| Fixture / bytes | Native | Reflection | Default | Metadata |
|---|---:|---:|---:|---:|
| Owned Flat /69 |1.570 /4368|5.795 /13760|5.556 /13824|5.740 /13824|
| Owned Nested3 /494 |5.774 /8320|29.949 /23064|26.471 /23128|26.994 /23128|
| Owned Nested10 /908 |10.167 /10656|51.580 /32040|49.458 /32104|49.935 /32104|
| Borrowed Nested3 /494 |5.686 /8232|27.764 /26072|26.627 /26136|26.718 /26136|
| Borrowed Nested10 /908 |9.687 /10568|52.550 /34216|52.878 /34280|53.252 /34280|

Native still faster in all these read fixtures. Generated reads remain metadata-driven. The raw base/candidate reports contain all per-row time ratios; these are not a before/after of PR322's separate native controls.

## New carrier and first-operation baselines (not optimization deltas)

PR325 tested `cf44d4445e1007cb459232c8fac09806c7eb0ff1`, integrated `a7ddf8e62cea6b90b1009ff8609474cf9c721740`. Evidence `stx-p4-async-bdn01-evidence`. Eight warm completed-MemoryStream public async operations; wrapper returned Task overhead included, no suspended transport or native XmlSerializer async peer. Writes use actual generated context options/metadata-driven binder, not direct handlers; string reads use the one built-in scalar path.

| Operation / bytes | Mean µs | B/op |
|---|---:|---:|
| Flat write Reflection /69 |1.620|5184|
| Flat write Default /69 |1.508|5248|
| Flat write Metadata /69 |1.517|5248|
| Escaped long write Reflection /27542 |102.382|5056|
| Escaped long write Default /27542 |100.714|5120|
| Escaped long write Metadata /27542 |100.770|5120|
| Scalar string read /28 |5.175|16528|
| Scalar string read /22017 |2736.019|185728|

PR326 tested `5af3a4ff4fe4fc388344ebd376929ae029447e61`, integrated `1f2a1f520040874e5831a638d8a9a37bd5e760be`. Evidence `stx-p4-cold-flat-probe01-evidence`. Separate process-fresh first-operation probe, five fresh processes per route, 69B Flat; includes new serializer/metadata/options/context setup and operation, excludes runtime startup and literal/sample setup. Retained first result validated after the interval. No reset of OS caches, no assertion that all runtime code was uncompiled. Allocation is synchronous calling-thread managed bytes only, not total process/JIT/native memory or BDN warmed B/op.

| Route | Median ms [min–max] | Median calling-thread B [min–max] |
|---|---:|---:|
| Native write |27.490 [27.402–28.308]|313248 [313248–313248]|
| Reflection write |35.631 [35.493–35.845]|52792 [52792–52792]|
| Default write |20.447 [20.387–20.817]|12824 [12824–12824]|
| Metadata write |26.467 [26.298–26.489]|15344 [15344–15344]|
| Native read |35.963 [32.416–41.968]|303696 [303696–303696]|
| Reflection read |51.010 [50.844–51.163]|67704 [67704–67704]|
| Default read |43.957 [43.847–43.992]|30424 [30424–36616]|
| Metadata read |43.555 [43.352–44.505]|36256 [30064–36256]|

Native-read latency and generated-read allocations vary. These are bounded descriptive medians/ranges, not a repeatability guarantee or general native ranking.

## Native token-layer baseline (PR327)

Evidence `stx-p4-token-bdn01-evidence`. All 18 warm cases use namespace-aware escaped Unicode literals and complete owned byte output or ordered QName/URI/value token arrays. Native stream reads use genuine `XmlReader`, public stream reads collect all batches; complete writes include construction, completion/disposal and array copy. Public span/31-byte sequence push reads are a separate category, with stable input segment setup outside the interval and no native direct push equivalent. Independent literal wire and ordered event hashes match every preflight. See [token-layer settings](../benchmarks/System.Text.Xml.Benchmarks/TOKENS.md#benchmarkdotnet-namespace-aware-token-matrix-157).

| Items / bytes | Operation | Native µs / B | Public µs / B | Public/native time / B ratio | Native/public MiB/s |
|---|---|---:|---:|---:|---:|
|2 /253|Stream read|2.311 /5504|3.236 /7872|1.40 /1.43|104.40 /74.57|
|2 /253|Write|0.868 /8248|1.846 /1936|2.13 /0.23|277.84 /130.73|
|160 /17317|Stream read|106.148 /120520|165.632 /147824|1.56 /1.23|155.58 /99.71|
|160 /17317|Write|34.428 /68136|104.947 /84192|3.05 /1.24|479.69 /157.36|
|10000 /1080037|Stream read|12044.621 /6596912|16174.212 /8996674|1.34 /1.36|85.52 /63.68|
|10000 /1080037|Write|2476.833 /4229174|6989.923 /5276607|2.82 /1.25|415.86 /147.36|

| Items | Public span µs / B / MiB/s | Public sequence µs / B / MiB/s |
|---|---:|---:|
|2|2.836 /3280 /85.06|3.001 /3280 /80.39|
|160|173.568 /106768 /95.15|169.467 /106768 /97.45|
|10000|13921.030 /6571054 /73.99|14101.058 /6571342 /73.04|

MiB/s = literal UTF-8 bytes per complete document divided by mean seconds and 1048576, not physical transfer speed. Ratios and throughput derived from raw unrounded means. Native faster in all six matched pairs; tiny public write uses fewer B/op but medium/large writes and all public stream reads allocate more. BDN short-iteration and multimodal warnings, 13–43 actual samples and outlier removals retained. No peak retention, isolated ASCII, multi-MiB or async/backpressure comparison. Warm suite now contains 226 cases /32 preflights plus separate cold correctness.

## Unselected experiments and remaining acceptance

Held experiments since PR322 are not shipped performance gains: `stx-p4-seen-map-on-omission01-evidence` (tiny allocation savings, 12/15 slower means); `stx-p4-small-context-on-name01-evidence` (−488B, nested3 Default +9.90%); `stx-p4-inline-writer-on-async01-evidence` and `stx-p4-inline-writer-crossover01-evidence` (−368/800B, persistent nested10 gains, but bypass controls reversed and nested3 Reflection +12.29% on reversed order). These observations do not establish order/JIT causality. No unchanged replay of those held designs.

The [proposed controlled regression procedure](PERFORMANCE-P4-PR322.md#regression-acceptance-still-open) remains unapproved as a numerical gate. Current broadened cold/token/async coverage is finite; broader payloads/profiles, actual suspended transport, package-consumer performance and peak-memory workloads remain open. Dedicated repeatable measurement hardware, workload-specific budgets derived from replicated baselines, variance/repeat policy and explicit exception authority still require owner approval. Ordinary CI runs correctness only. No library-wide native performance acceptance, release or publication is implied.
