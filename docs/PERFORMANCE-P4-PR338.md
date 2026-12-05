# P4 measurement supplement through PR338

Acceptance snapshot: PR338 tested `12fd5282046026e2fc2b1aa2ec7243b1e92dd2b5`, tree `7fa70abdc385e6c0d130de76ce237381c306aabc`, integrated `2e262a5283acb0155ffef6eb27b212556ef0b731`. Earlier accepted windows are preserved in [PR322](PERFORMANCE-P4-PR322.md) and [PR327](PERFORMANCE-P4-PR327.md). This is a descriptive revision-specific supplement, not milestone completion or a controlled cumulative speedup. Generated reads still use metadata.

Warm out-of-process BDN 0.15.8 DefaultJob; SDK10.0.300/.NET10.0.8; Ryzen9 5900X Linux x64; sequential CPU2 affinity. Mean elapsed µs and managed B/op, not CPU-counter time, peak heap or retention. Raw full JSON, controls/intervals/samples, commands, actual executed child Core and generated-source identities, qualification and negative evidence remain in the named local `/var/tmp/` roots. Different measured windows, harnesses, transport and source/package modes are not directly comparable across revisions. Setup and Dry are correctness, not timing.

## Accepted matched changes

| PR / tested head / integrated commit | Measured evidence root | Selection (matched own comparator) |
|---|---|---|
|328 `c6bf4414089eeb14f9781e8c9dd6de9f3534e5b2` / `6b017b98225c4531cf1340be777385dc4a7779b9`|`stx-p4-lazy-prefix-shadow-set01-evidence`|Lazy writer prefix-shadow set; 30+30 actual, 14 affected save416/592/4816/9744B (7.10–56.18%), 13/14 means lower. Nested3 Default **+19.92%** time, 10008→5192B: explicit allocation/latency tradeoff.|
|329 `c25bf6e48369480ade0df101c8d7ce8a4eea916b` / `a2560709833d2f99304010428d322f1cc620abfa`|`stx-p4-complete-buffered-name01-evidence`|Complete ordinary buffered unprefixed names; 20+20 actual, all15 library read means lower10.27–21.64%, B/op unchanged.|
|330 `b04017ee0dce3c01120151abe3497a12a5509bf3` / `4c639107698a95a1f1bedc857f1d3e839b601628`|`stx-p4-wide-numeric-handlers01-evidence`|Direct generated wide numeric elements and attributes; 24+24 actual, eligible present/nil Default −56.36/−48.97% time, −59.97/−47.13% B. Flat Metadata +5.44%; no neutrality.|
|332 `b3aeed66450b0786c7ce62262936c6d1e14c76a7` / `97fb842bdbd94fa869b807ef020e3cf5d5d896bd`|`stx-p4-indexed-writer-members-on-dictionary01-evidence`|Indexed immutable member traversal, 24+24 actual, all16 affected save64/320/768B (1.72–14.91%), means lower0.75–25.18%; elevated owned3 Default comparator, overlapping owned3 Reflection intervals.|
|336 `6ad4779e4ec913fdd36418902bdc713e0b054fc6` / `3033c3d1d5f71b778a68f33987892c0cbffd97b4`|`stx-p4-nullable-attribute-handlers01-evidence`|Direct optional nullable int/bool attributes; 18+18 actual, two library-only Default gains; no equivalent native nullable value attribute model.|
|338 `12fd5282046026e2fc2b1aa2ec7243b1e92dd2b5` / `2e262a5283acb0155ffef6eb27b212556ef0b731`|`stx-p4-integral-width-on-large01-evidence`|Direct additional nonnullable integral widths; 16+16 actual; new Default −65.99% time/−69.10% B; initial existing wide-numeric control +35.58% HOLD, specific counterbalanced discriminator below.|

Final acceptance receipts (`integration.json` in each root): PR328 `stx-p4-lazy-prefix-summary-gate01-evidence` (tree `1cb786e454d890c343af42311a22ccf112655e30`); PR329 `stx-p4-complete-buffered-name-gate01-evidence`; PR330 `stx-p4-wide-numeric-handlers-gate01-evidence`; PR332 `stx-p4-indexed-writer-members-gate01-evidence`; PR336 `stx-p4-nullable-attribute-handlers-gate01-evidence`; PR338 `stx-p4-integral-width-on-large-gate01-evidence`. PR328 measured the production component `799af85b9247047c0cfef13ccf328d6977cc3cad` before adding the independent PR327 doc supplement. PR332 was measured after applying its exact patch on the dictionary harness. PR330/336/338 used explicit current-Core capabilities and genuine previous-Core packaged analyzer fallback tests, not a second parser or generated read path. Native peers remain genuine, and only equivalent model/carrier operations are compared.

PR329 candidate read means µs / B/op:

| Fixture / bytes | Native | Reflection | Default | Metadata |
|---|---:|---:|---:|---:|
|Owned Flat /69|1.545 /4368|5.105 /13760|4.991 /13824|4.993 /13824|
|Owned Nested3 /494|5.627 /8320|24.436 /23064|23.188 /23128|22.370 /23128|
|Owned Nested10 /908|9.534 /10656|42.383 /32040|40.736 /32104|42.612 /32104|
|Borrowed Nested3 /494|5.591 /8232|22.292 /26072|23.101 /26136|21.559 /26136|
|Borrowed Nested10 /908|9.601 /10568|41.896 /34216|40.534 /34280|41.393 /34280|

All native reads faster and lower B/op. The PR332 indexed traversal candidate Nested10 owned write means µs / B: N4.418/10248, R18.947/6832, D16.548/6896, M16.996/6896. Native faster while library allocates less in that fixture. These are separate windows, not a matched read/write ratio across PRs.

| Generated Default eligible owned writes | Base→candidate µs | Base→candidate B/op | Candidate genuine native µs / B |
|---|---:|---:|---:|
|PR330 wide present|3.946→1.722|4656→1864|1.101 /8744|
|PR330 wide nil|5.589→2.852|6976→3688|1.375 /8944|
|PR336 nullable attributes present|2.172→0.775|3864→1440|not comparable|
|PR336 nullable attributes omitted|1.174→0.432|2832→1008|not comparable|
|PR338 integral widths /185B|3.068→1.043|4272→1320|0.944 /8632|

PR336 corresponding 99.9% BDN reported intervals [2.154,2.190]→[0.771,0.780] and [1.166,1.182]→[0.429,0.435] µs; other16 allocations unchanged, means −2.18..+3.51%. Within-run intervals alone are not between-run repeatability. PR330 native nil uses a distinct equivalent literal prefix and byte size. No blanket native superiority.

PR338 original actual evidence (`measurement-result.md`) retained the +35.58% WideNumeric present Default control (1.694601→2.297488µs,1864B unchanged), despite byte-identical existing emitted handler and unchanged warmed serializer path. Raw base iterations transitioned from about2.30 to1.69µs while the shorter candidate run stayed near2.30µs. Independent initial HOLD, not dismissed as noise. Specific counterbalanced discriminator (`crossover/decision.md` and raw block receipts), only WideNumeric present Native/Default, candidate/base/base/candidate, ordinary warmups and 40 actual samples per method/block (320 unfiltered observations). Paired opposite-order last20 median ratios:

| Pair | Default candidate/base | Native candidate/base |
|---|---:|---:|
|candidate-first / base-second|0.99287|1.00486|
|candidate-last / base-third|0.98817|0.96238|

Both pairs meet the predeclared specific ±5% phase/control discriminator, with no sustained adverse late candidate phase. Early transitions and isolated spikes remain in evidence; mixed-phase retained intervals do not establish broad latency neutrality or JIT causality. Fresh independent SELECT narrowly, original new-profile gain preserved, native still faster in the integral-width fixture. No approved performance budget or repeatability claim.

## New durable baseline coverage (not optimization deltas)

PR331 tested `5c47b9d7e32e826e2ef91850a3b68ed5b3218891`, integrated `b105e794bb5fa6f9e2f936349abc0efe1e61a20e`; evidence `stx-p4-dictionary-bdn01-evidence`. Library-only dictionary members, no equivalent native IDictionary operation. 18 actual; key/value and independently pinned literal hashes, complete owned byte/span routes, both generated modes metadata.

| Entries / bytes | Operation | Reflection µs / B | Default µs / B | Metadata µs / B |
|---|---|---:|---:|---:|
|4 /256|Read|13.047 /20536|12.052 /20600|12.294 /20600|
|4 /256|Write|4.496 /4728|4.490 /4792|4.550 /4792|
|256 /14561|Read|908.184 /465752|595.960 /465816|695.007 /465819|
|256 /14561|Write|206.861 /111472|211.218 /111536|210.864 /111537|
|4096 /236948|Read|12634.247 /7292010|13517.748 /7292128|10442.340 /7292080|
|4096 /236948|Write|3575.285 /1747135|3402.861 /1747199|3418.091 /1747210|

Read256 Reflection interval 733.216–1083.152µs; mixed timing ordering, no generated speedup claim.

PR333 tested `fd9d94b8ee67d50b251136d87d8143733a074fc9`, integrated `4ece60a03a14cdad81bdc36685699af3d955de96`; evidence `stx-p4-string-bdn-on-indexed01-evidence`. Complete public string operations (68/494/908 UTF-16 units), genuine fresh native StringWriter/Reader lifecycle and EOF, generated metadata, no timed benchmark transcoding. 24 actual means µs / B:

| Shape | Operation | Native | Reflection | Default | Metadata |
|---|---|---:|---:|---:|---:|
|Flat|Read|1.627 /12184|4.220 /13152|4.132 /13216|4.834 /13216|
|Flat|Write|0.769 /14680|2.393 /4416|2.300 /4480|2.312 /4480|
|Nested3|Read|5.683 /14864|21.394 /21560|19.674 /21624|19.787 /21624|
|Nested3|Write|2.401 /16624|13.638 /11840|13.090 /11904|12.757 /11904|
|Nested10|Read|9.617 /15952|40.747 /29704|36.921 /29768|37.086 /29768|
|Nested10|Write|4.513 /18496|26.028 /19592|24.880 /19656|25.159 /19656|

Native faster all; library read B higher all, write B lower Flat/Nested3 but higher Nested10. String results must not be interpreted as UTF-8 throughput.

PR334 tested `ea572bb9cc9a5a15a2dae5fb26afdee32a55331e`, integrated `6e59bd3bc611ee11f4f8c05b8377759ceb3c51ae`; evidence `stx-p4-package-bdn01-evidence`. Separate exact-version package-consumer mode, offline feed/cache and actual compiler/executed child payload provenance. Genuine sealed b3aeed6 RR packages, byte-array/span24 actual. Source mode was Dry only: no source/package timing comparison. µs / B:

| Shape | Operation | Native | Reflection | Default | Metadata |
|---|---|---:|---:|---:|---:|
|Flat|Read|1.506 /4368|6.018 /13760|5.863 /13824|5.048 /13824|
|Flat|Write|0.629 /8296|1.700 /2824|0.696 /1040|1.623 /2888|
|Nested3|Read|5.635 /8320|24.335 /23064|20.701 /23128|22.997 /23128|
|Nested3|Write|2.314 /9192|10.999 /4808|10.836 /4872|10.645 /4872|
|Nested10|Read|9.583 /10656|42.502 /32040|39.656 /32104|39.981 /32104|
|Nested10|Write|4.287 /10248|19.949 /6832|17.067 /6896|18.659 /6896|

Native faster all; library read allocations higher, write lower. Later finite package smoke tests are correctness, not package timing improvements or deployment.

PR335 tested `361bbf34e7c2be422013873827d99c24d3f194ee`, integrated `ce6e8781dc3105220ee5b772bf044f4ef27abb09`; evidence `stx-p4-suspended-async-bdn01-evidence`. One genuinely incomplete synthetic memory-transport transfer, queued release, public completion, literal/value/ownership/EOF/flush witnesses. Four actual, no native async peer. Reflection/Default/Metadata Flat69B writes 5.038±0.179/4.965±0.197/4.992±0.194µs, 5768/5832/5832 B/op; scalar28B read9.774±0.182µs,17832B. Write intervals overlap. No physical I/O, actual backpressure, multi-suspension, exact cross-thread type attribution or peak memory claim.

PR337 extends the owned byte/span nested size ladder: measured `1549ae99bfb24e9ee5a6ca63fda1faa029d7fad2`, hosted ancestry-only head `ddae11628983b71ddc826785f5f97202148fce9f`, tree `246679cfd84529ea774e0749877986f7efd1d05e`, integrated `b014efade2ce8755c706d9580458c4eda9e3b499`. Evidence `stx-p4-large-nested-bdn01-evidence` (`integration.json` binds both tested heads and integrated tree). Both generated modes remain metadata-driven, native uses the same literal bytes and full value oracle. The original full Dry child was archived; a subsequent filtered Dry reused its path and failed provenance qualification. The reused child and first failure remain retained; only the filtered stage was rerun with a fresh child before actual measurement. An ancestry-only non-force merge resolved the parent squash conflict without changing the tested tree, followed by fresh successful hosted checks at the new exact head. Source14/package12 local receipts; 310 full Dry, 46 preflights, 16 filtered Dry and 16 actual; package smoke16 Dry only.

| Items / bytes | Operation | Native µs / B | Reflection µs / B | Default µs / B | Metadata µs / B |
|---|---|---:|---:|---:|---:|
|256 /19814|Read|164.613 /61784|815.078 /351915|790.579 /351976|785.024 /351976|
|256 /19814|Write|78.903 /79168|341.240 /109025|340.638 /109089|327.497 /109089|
|32768 /2632314|Read|23803.044 /5790473|116080.623 /42493376|109568.308 /42493104|108369.999 /42493104|
|32768 /2632314|Write|12217.272 /11271173|43684.981 /14942896|44183.002 /14944260|75659.280 /14941008|

| Items | Operation | Default/native time / allocation ratio | Native/default MiB/s |
|---|---|---:|---:|
|256|Read|4.80 /5.70|114.79 /23.90|
|256|Write|4.32 /1.38|239.49 /55.47|
|32768|Read|4.60 /7.34|105.46 /22.91|
|32768|Write|3.62 /1.33|205.48 /56.82|

MiB/s is literal document bytes per complete operation divided by mean seconds and 1048576; ratios use raw means, not rounded display values. Every comparable native mean is lower and every library allocation is higher; large Metadata write is notably elevated. No measured speedup, independent-run repeatability, physical I/O, peak heap or retention claim follows. New medium/multi-MiB object coverage does not extend borrowed/string/cold/suspended carrier dimensions.

## Negative evidence and remaining acceptance

Additional held experiments are not shipped gains. Exact decision receipts and raw evidence under `/var/tmp/`:

- `stx-p4-start-node-on-name01-evidence/measurement-result.md`: fused start node/frame, small allocation gain, Flat Default +41.68%.
- `stx-p4-direct-string-content01-evidence/measurement-result.md`: direct string content, −192B nested, mixed regressions.
- `stx-p4-sync-reader-facade01-evidence/measurement-result.md`: sync reader facade, unchanged B, mixed means.
- `stx-p4-writer-encoding-observation01-evidence/measurement-result.md`: strict encoding observation, −144B, owned3 Default +23.01%.
- `stx-p4-complete-buffered-text-on-string01-evidence/measurement-result.md`: complete buffered text, −280B nested, plain-long Reflection +11.28%.
- `stx-p4-reader-member-policy-flags01-evidence/measurement-result.md`: reader policy flags, −32/160/384B, Flat Reflection +37.80%.
- `stx-p4-defer-declaration-maps01-evidence/measurement-result.md`: declaration map deferral, −240B, Borrowed3 Default +13.54%.

No unchanged retries. Refreshed accepted-profile diagnostics under `stx-p4-current-read-after-name01` and `stx-p4-current-write-profile01` are sampled stack/allocation ticks, not additive time or exact bytes per type. Reader profile after PR329 still identifies collection, scalar-content and parser work. The subsequent accepted large nested diagnostic `stx-p4-large-nested-read-profile01/receipt.md` used the exact PR337 2,632,314B fixture on genuine accepted6ad4779 Core (same source as the capture revision). Separate owned marked120/40 complete reflection read operations, 7685 managed stack samples and14928 allocation ticks, no lost/missing attribution. Node5588/String4926/ElementFrame2335 ticks motivate hypotheses, not exact type bytes/object counts or predicted savings. Generated direct reads remain open.

The [proposed controlled regression procedure](PERFORMANCE-P4-PR322.md#regression-acceptance-still-open) is not an approved numeric gate. Dedicated repeatable hardware, replicated baselines/workload-specific budgets, between-run variance, repeat/exception authority remain owner decisions. Ordinary CI gates correctness only. Broader carrier/profile/retention and native comparison goals remain open; these snapshots do not claim release, deployment or library-wide native acceptance.
