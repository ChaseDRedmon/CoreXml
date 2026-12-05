# P4 measured progress through PR322

Snapshot: accepted source [`72af497a5f87fdb8ff934883aa422825212049a3`](https://github.com/ChaseDRedmon/System.Text.Xml/commit/72af497a5f87fdb8ff934883aa422825212049a3), tree `95fc16eac87f94fa4c01c307d2673d5a46849cda`. Scope: #156/#158/#159/#160/#279/#284/#285 and related writer shape work. This is a **partial delivery record**, not P4 completion, a release benchmark, or a whole-library native-superiority claim. Unmerged experiments are excluded.

## Evidence and measurement boundary

The rows below summarize individually accepted **matched comparisons**, each with its own base, candidate, harness and measurement window. Do not multiply the percentages or use them as one end-to-end baseline comparison. Some accepted commits contain later test, documentation, or benchmark-only changes; the evidence records the measured production delta and actual child binaries. The final tested source and integrated tree were independently qualified before each merge. Exact raw reports and commands are retained at the listed local evidence roots (paths relative to `/var/tmp/`); they are not public artifact downloads. Earlier experiments with superseded child directories retain explicit archive limitations in their receipts.

Warm out-of-process BenchmarkDotNet 0.15.8 DefaultJob, .NET10.0.8, SDK10.0.300, Linux x64, Ryzen 9 5900X, sequential CPU2 affinity. Each measured operation has a literal/value setup oracle, genuine native control where applicable, repeated samples and allocated bytes/op. Times are elapsed means, not CPU-counter time; B/op is not peak heap. Dry and correctness preflights are not timings. See [benchmark commands and settings](../benchmarks/System.Text.Xml.Benchmarks/README.md). The snapshot's durable suite is 160 cases (136 owned byte-array/span plus 24 borrowed synchronous MemoryStream), 20 preflights. Later suite growth does not amend this snapshot.

## Accepted matched measurements

`µs` is time per complete operation; `B` is allocated bytes per operation. The table is representative, not a substitute for all rows and intervals in the reports. Accepted source heads are listed separately from the measured comparator because component/reapplied patches may precede final qualification.

| PR / accepted head | Measured comparator | Evidence root(s) | Result and limitation |
|---|---|---|---|
| #306 `a0f2e516a10c2e3e88888f7d1d52dbdf82453f41` | `69287ecba3bfa4055cbbbb85c5839eac049a09b0` | `stx-p4-generated-current01-evidence` | Generated attributed write 2.25441→0.77259 µs, 5792→1408 B; native 0.59475 µs. |
| #307 `2e8e3477f885bf961f1f15571b7f31cc30d42c1b` | `ba6da3772166cf5ebba7624eddb33f594a680329` | `stx-p4-shared-costs01-evidence`; `stx-p4-durable-bdn01-evidence/final-{main,combined}` | Nested shared reader means about 9–14% lower, allocation unchanged; shared writer saves 7840/15680 B at 3/10 items, mixed timing. |
| #308 `f7a87f32cbd3edf58e9782d09f05b1fa581d6aa6` | `2e8e3477f885bf961f1f15571b7f31cc30d42c1b` | `stx-p4-buffered-reader01-evidence`; `stx-p4-buffered-reader-bdn01-evidence` | Synchronous buffered peek component `0c93fdb1ac93888dd39f32fc4730e87714c3905b`: owned read means −26.82–40.35%, same allocation. Durable BDN harness added. |
| #309 `317414b934f674414d2f3b089373a6ec841f0c97` | `265c87829e73d351d39954bd18c1294fb086c7ec` | `stx-p4-reader-allocations-combined01-evidence` | Lazy attributes + bounded scratch reuse −6.32–35.24% allocation, mixed elapsed. Earlier component archive limitations retained separately. |
| #310 `b4b11eaeb275a4662d6c465b635fa052425d6b70` | `1a105cd8d6fc4e982d15ca9454efd2fb2dfebdbd` | `stx-p4-reader-empty-node01-evidence` | Shared empty node −4.47–27.62% allocation, time −5.08 to +0.26%. Broad value-node experiment held. |
| #311 `be5cad46930ae5d577bd18cb1634ba816297f48f` | `b4b11eaeb275a4662d6c465b635fa052425d6b70` | `stx-p4-buffered-character-read01-evidence` | Larger 908B reads −5.76–10.45% time, same allocated bytes; smaller mixed, native 908B +4.85%. |
| #312 `5f2f0b500ffb89b4431816089ed84b5ef60502e9` | `be5cad46930ae5d577bd18cb1634ba816297f48f` | `stx-p4-generated-nullable-write01-evidence` | Eligible Default nullable writes −53.54–58.47% elapsed, −59.82–74.86% B/op. Separate equivalent native nil literals (p2 vs xsi), native faster. |
| #313 `f55de262d0ad8c4ab33437b1009873a3ba935c0b` | `5f2f0b500ffb89b4431816089ed84b5ef60502e9` | `stx-p4-writer-reuse-scope01-evidence` | One retired scope: nested10 reflection 29000→20152 B, generated 29064→20216 B; timing mixed, ordinary attributed +8 B. |
| #314 `306b6fea00d647781a7a2aff96521945349d93ab` | `f55de262d0ad8c4ab33437b1009873a3ba935c0b` | `stx-p4-owned-byte-buffer01-evidence` | Direct ordinary owned output buffer −448 B on all14 ordinary rows; direct/native unchanged allocations, variation prevents universal timing claim. |
| #315 `61b41a84d68d23e28e11ff13daa4c3ceac713dcd` | `306b6fea00d647781a7a2aff96521945349d93ab` | `stx-p4-owned-byte-read-buffer-only01-evidence`; `stx-p4-byte-read-long-text01-evidence` | Byte-only sizing component `aae2b6a5a818b257346eb8da661753c586c57631`: −6.88–22.89% allocation, some nested means +6.53–7.92%; not latency-neutral. Retained long-text benchmark expansion; two-buffer/ASCII writer held. |
| #316 `920b69a2a3b175a20435e37836f17b9514170b6a` | `61b41a84d68d23e28e11ff13daa4c3ceac713dcd` | `stx-p4-generated-text-write01-evidence` | Four eligible Default string-text writes −9.70–45.38% time, −22.56–59.00% B/op; native faster. |
| #317 `aeaa810a522fc0bb0a97a7d1427f8a69eaa696f5` | `920b69a2a3b175a20435e37836f17b9514170b6a` | `stx-p4-utf8-ascii-on-text01-evidence` | Nine flat/nested owned reads −4.14–10.99% means; escaped-long −5.87–11.74%; B/op essentially stable; other long-text timings mixed. |
| #318 `ff3acffb6b7e073962ebf4c8b60e1778d6c83d85` | `e4a096311c3891a144d4576db65eff3875732e25` | `stx-p4-generated-default-namespace01-evidence/attempt02`; `stx-p4-generated-namespace-on-decoder-gate01-evidence` | Default inherited 2.420→1.125 µs /4616→1872 B, mixed namespace 3.738→1.796 /5840→2440. Measured before decoder reapplication; not a fresh decoder-parent comparison. Native faster. |
| #319 `d9ad0a4a8287035c6ac29e392be0fb9b0fe88850` | `ff3acffb6b7e073962ebf4c8b60e1778d6c83d85` | `stx-p4-second-spare-on-namespace01-evidence`; `stx-p4-second-spare-borrowed-gate01-evidence` | Second scope saves 856/2368 B nested3/10, +8 B shallow ordinary; timing mixed, including nested3 Metadata+9.32% and attr Reflection+5.27%. Also adds actual borrowed-stream baseline. |
| #320 `e738495b73baccf6d4c85ecba44e0c1d1b7d883a` | `d9ad0a4a8287035c6ac29e392be0fb9b0fe88850` | `stx-p4-generated-flat-indent01-evidence` | Eligible indented Default 2.438→0.869 µs,4432→1032 B; native 0.815 µs. Other library +8 B except indented Metadata+40 B; mixed elapsed. |
| #321 `70f811d412365834f106b1e9582de11c5d303ad6` | `e738495b73baccf6d4c85ecba44e0c1d1b7d883a` | `stx-p4-printable-text-on-indent01-evidence` | All24 library read means lower; plain10k Reflection558.017→11.996 µs, Default530.296→11.822, −776 B; other shapes remain slower than native. |
| #322 `c34a2140b3b3f4fec682433fe4d348bec6fdea5c` | `70f811d412365834f106b1e9582de11c5d303ad6` | `stx-p4-transient-node-on-printable01-evidence` | All15 library read rows lower allocation, flat−664/nested3−5368/nested10−10856 B. Owned nested10 time +2.58–3.83%; not latency-neutral. |

The historical audit (`stx-p4-audit01/final-audit/audit-report.md`) and six historical performance PR current-applicability review (`stx-p4-open-pr-current-validation02/report.md`) remain separate. Held historical changes and unsuccessful experiments are not included in accepted measurements. None of the rows constitutes direct generated read dispatch, a new parser, or a general AOT promise.

## Recent native controls

Each row is one matched run's **candidate** mean µs / B per complete read; do not treat rows from different runs as a before/after comparison.

| Read fixture | Native | Reflection | Default | Metadata |
|---|---:|---:|---:|---:|
| PR321 plain10k owned | 13.816 / 92816 | 11.996 / 79296 | 11.822 / 79360 | 14.645 / 79360 |
| PR322 owned nested3 | 5.745 / 8320 | 32.479 / 23064 | 32.163 / 23128 | 32.637 / 23128 |
| PR322 owned nested10 | 9.582 / 10656 | 59.565 / 32040 | 56.831 / 32104 | 57.468 / 32104 |
| PR322 borrowed nested3 | 5.763 / 8232 | 33.567 / 26072 | 31.990 / 26136 | 29.850 / 26136 |
| PR322 borrowed nested10 | 9.727 / 10568 | 57.623 / 34216 | 55.028 / 34280 | 56.404 / 34280 |

Plain reflection and Default read are narrowly faster than native in the PR321 fixture; nested native remains materially faster and allocates less. See the corresponding `bdn-candidate/actual-artifacts/**/results/*-report-full.json` (or `**/*-report-full.json` under that root) for raw means, intervals and allocation. PR319's `stx-p4-second-spare-borrowed-gate01-evidence/borrowed-baseline.md` records all24 actual final-artifact borrowed MemoryStream cases. All native means lower there; flat library stream writes allocate less, nested routes more. That baseline is not a matched stream before/after gain.

## Regression acceptance still open

Ordinary CI gates build, regression and literal/value preflight correctness, not benchmark timing. P4 still needs controlled repeated baseline measurements, raw token/async and cold-start coverage, workload-specific regression budgets and an owner-approved exception policy. Until a dedicated repeatable measurement environment and budgets are agreed, **there is no active numerical regression threshold**. Proposed protocol for such a gate:

- Predeclare exact source/fixture/carrier/runtime/host configuration, operation boundary and separate latency/allocated-byte budgets before measuring a candidate. Compare complete equivalent operations with same harness and native controls; archive actual child identities, raw samples/intervals and allocation results.
- Derive budgets from repeated controlled baseline variation and workload requirements; do not set a blanket percentage from unrelated fixtures. Report the whole selected matrix, including slower or noncomparable cases. Treat drift and overlapping intervals as uncertainty, not a speedup. A repeat requires a specific discriminating question, not a search for favorable numbers.
- Preserve material regressions and the explicit approved reason for an allocation/latency tradeoff. Independent review and exact-head correctness/package/integration gates remain required. Rejected and held experiments stay in evidence. Only enforce a budget after its baseline, variance/repeat policy and exception authority are approved.

This is a proposed procedure, not a configured or accepted timing gate. No release/publication or paid measurement authorization is implied.
