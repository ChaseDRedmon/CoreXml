# Actual consumer compiler diagnostics (#14)

> **Current live fixture contract (`main`):** `NegativeConsumer.cs` covers **126 serializer routes** (`Route00`–`Route125`) plus **6 reflection acquisitions** (`Reflection0`–`Reflection5`) = **132 sites**, matching `route-policy.json` (`126` `serializerRoutes` + `6` `reflectionAcquisitions`) and `expected.json` (`132` `IL2026` + `132` `IL3050` diagnostics in `current`, `0` in `positive` and `analysis-disabled`). This `README.md` is retained as a required fixture contract file for `tools/stx-workflow` (`warnings.rs`). The subsections below record the historical epoch migrations (`42 -> 46 -> 58 -> 126` routes) in reverse chronological order.

## Staged text ranges

Relative to `64c98c8164bcd4dd5fc103ddf0e0f1b85cf4e488`, the two flat async writer routes
(44 and 45) now pass string ranges directly to the owned writer. Each route replaces
`chain/3/anchors/0` with the new `WriteFlatRootAsync` body. The old `chain/5` callback
gives way to three local functions at indices 5–7. `WriteRangeAsync` selects the full string
or a segment, `BeginStage` checks cancellation and resets the stage, and `DrainStageAsync`
checks cancellation and writes at most 4,096 bytes per call. The unchanged `Prepare` hop
moves from index 6 to 8.

`migration.flatWriterRanges` records the new source blob. The inventory grows from 218
to 222 hops and from 440 to 444 anchors. The other 83 chains, all 85 serializer identities,
six reflection acquisitions, warning expectations and historical pins stay unchanged.
Two mutation checks reject a lost range offset and a skipped stage reset.

## Task await policy (#659)

Relative to `455eb8ba0467fb7cbd071b701c91100fd97f3f2e`, only four of 440 anchors change.
Routes 42 and 43 pin `reader.GetValueAsync()` in `ReadAsyncScalar`. Routes 44 and 45 pin
`destination.FlushAsync(token)` in `WriteFlatRootAsync`. Each now requires
`ConfigureAwait(ConfigureAwaitOptions.None)`. The exact JSON pointers and new source blobs are
under `migration.taskConfigureAwait`. All 85 serializer routes, six reflection acquisitions,
consumer diagnostics, forwarding, historical pins and other anchors are unchanged.

Two additional mutations in `WarningConsumerBindingTests` must fail the chain check. One
recaptures the context on the read. The other suppresses faults and cancellation on the flush.

## Additive CoreXmlWriter/CoreXmlReader overloads (#258)

`NegativeConsumer.cs` lines 63–74 append `Route46`–`Route57` covering the 12 new `CoreXmlWriter` / `CoreXmlReader` `Serialize` and `Deserialize` overloads (4 `XmlSerializerOptions?`, 4 `XmlSerializerContext`, 4 `XmlSerializerOptions` + `XmlTypeInfo`). The live contract is **58 serializer routes + 6 reflection acquisitions = 64 sites**, requiring **64 IL2026 + 64 IL3050 errors (128 total)**. Positive and analysis-disabled roles still require zero diagnostics. `WriteRoot` gains `bool disposeWriter = true` so caller-owned `CoreXmlWriter` overloads preserve writer ownership without disposal, and `route-policy.json` records `route-46`–`route-57` alongside the updated `WriteRoot` hop.

## Additive async warning migration (#14 comment 7172807163)

At base `159286d1e69fe9d2344c5877024d1d21947118ed`, the live contract is **46 serializer routes + 6 reflection acquisitions = 52 sites**, requiring **52 IL2026 + 52 IL3050 errors (104 total)**. Positive and analysis-disabled roles still require zero diagnostics. The standalone recipe and shared CLI use the additively extended `expected.json` and unchanged exact jq checker; aggregate counts alone are not acceptance.

NegativeConsumer lines 1–58, all 48 old expected records, all 42 old route chains, reflection patterns, warning-free controls and baseline provenance are retained. Lines 59–62 append four literal signature/source-file/DocID records. The binding overlay parses all four partial source files together and selects direct serializer members. Async chains bind preparation, reader setup, scalar reads and write engines; enumeration also checks construction, GetAsyncEnumerator, MoveNextAsync, MoveCore and Content. Source mutations cover async preparation/setup, deferred movement/scalar calls and explicit metadata loss. Historical loop23 remains 41+6=47, and the corrected pre-async oracle remains 42+6=48; neither is relabeled.

The migration is source-only pending fresh independent review and coordinator-authorized combined V1/W1 regression and separate build. No new compiler, trim or AOT execution result is claimed. Older phase notes below describe their original 42/48 inputs, not the current recipe.


## Reader-retirement source migration (NR-W1-fixture-source, #7)

Source HEAD: `2add10052469c623ea3d3bc71c602a89a39644d5`. Historical `sourcePins` and the earlier migration fields are unchanged; `migration.readerRetirement` appends this source-only contract. The retained historical `sourcePins.consumerExpected.jsonGitBlob` (`d32ef54980247e12b00aac28a0998cbb2be7f238`) matches `119bf64168a409151989886e769e4d7950763caf`, not the older `sourcePins.head` (`39dec44b...`); this is a mixed-epoch fixture pin, not a single-commit provenance assertion. Actual source Git blobs:

| Source | Git blob |
| --- | --- |
| `XmlSerializer.AsyncRead.cs` | `12ee3bb31e02ce67020d20c05c63ccd31266e9e5` |
| `XmlSerializer.AsyncEnumerable.cs` | `43b1abcef56188b8daca7bdb11719cd0d78967a5` |
| `XmlSerializerOptions.cs` | `12552eac88bb21bd7212fc1acb3ab666171433ca` |
| `DepthLimitedXmlReader.cs` | `fd67bb8cdf19264e8c81d7bb8a75588d98f52008` |

Exact anchor ledger (each named hop has one whole-body token anchor):

| Route | Existing anchors migrated | Added anchors | Before → after |
| --- | --- | --- | --- |
| 42 | `DeserializeAsyncCore<T>(Stream,XmlSerializerOptions?,CancellationToken,bool)`; `ReadAsyncNode` | `ReadAsyncScalar(CoreXmlReader,Type,XmlSerializerOptions,CancellationToken)` | 5 → 6 |
| 43 | `DeserializeAsyncEnumerableCore<T>(Stream,XmlSerializerOptions?,CancellationToken,bool)`; `ScalarAsyncEnumerator.MoveCore`; `ScalarAsyncEnumerator.Content`; `ReadAsyncNode` | `ScalarAsyncEnumerator.Cleanup`; `ReadAsyncScalar(CoreXmlReader,Type,XmlSerializerOptions,CancellationToken)` | 9 → 11 |

Both `ReadAsyncNode` keys migrate from `(CoreXmlReader,XmlSerializerOptions,CancellationToken,BomObservingStream?)` to `(CoreXmlReader,CancellationToken)`, with exact expression-body anchor `=>((DepthLimitedXmlReader)reader).ReadAsync(cancellationToken)`. Total serializer anchors: **262 → 265** (six existing anchor leaves replaced, three added; two existing entry-key leaves changed). Public/private qualification forwarders, `Prepare`, enumeration acquisition/movement anchors and all other **44 complete route chains**, including actual writer paths, remain exact. Token derivation discards only trivia and preserves literal text; independent comparisons against 18 unchanged whole-body anchors across routes 42–45 confirmed the old syntax convention. The full token strings are in `route-policy.json`, not abbreviated matchers.

Semantic checks retain Core metadata import `All` and `ignoreAccessibility`. They bind the actual options owner and exact `CreatePublicByteReader(Stream,bool) -> DepthLimitedXmlReader` versus `CreateCandidateReader(Stream) -> CoreXmlReader` overloads, and actual `DepthLimitedXmlReader.ReadAsync(CancellationToken) -> ValueTask<bool>`. Scalar/node/nil helper calls must bind local serializer declarations; `Cleanup` must bind the local `ScalarAsyncEnumerator<T>`. Deleted `BomObservingStream` embedding/overlay and obsolete reader settings/native-selector/XmlReader/AsyncReadStream owner branches are removed. Actual writer `settings.Async`, `XmlWriter.Create`, writer constructions and other writer checks remain.

Mutation ledger: the nine partial-source controls remain nine. Replace the scalar native-selector predicate with the real scalar factory-arm swap, the enumeration native-selector branch with the real enumeration factory-arm swap, and reader `settings.Async` with `ReadAsync(cancellationToken)` → `ReadAsync(CancellationToken.None)`. Retain preparation, public/private qualification, writer admission/options, deferred movement, scalar type and explicit write-metadata controls, plus all existing JSON, consumer identity, synchronous source and writer controls. Add one actual wrong-owner control: a source-only `FakeAsyncReader.ReadAsync(CancellationToken)` returns `default`; the changed cast/receiver must first bind that fake source symbol (name, owner, parameter and return type asserted), then fail with `chain: unbound or lookalike call:` before JSON/token equality. It is not a synthetic native selector or an executed reader.

All **46 serializer + 6 reflection** identities, DocIDs, signatures, consumer bytes/line inventory, expected warning records and warning-free controls are unchanged. Diagnostic contract remains exactly **52 IL2026 + 52 IL3050 errors (104 total)**; positive and analysis-disabled controls require zero diagnostics. Static JSON/source comparisons are not Roslyn execution, compilation, runtime acceptance or readiness approval. No .NET/tests/build/runtime/network gate was run for this migration; fresh independent source review and coordinator-authorized verification remain required.

## Synchronous owned-writer migration (NW-W1, #7)

Source HEAD: `bde31100cb9f8c538dc24cede3ff9d808c68690c`. Historical pins and migration records remain unchanged; `migration.writerRetirement` appends the actual `XmlSerializer.cs` blob `b62bc66f89d6636b10441c57071cbd731e3cd5d5` and checked `XmlSerializerOptions.cs` blob `12552eac88bb21bd7212fc1acb3ab666171433ca`.

Exactly **36 existing anchors** change in **18 synchronous chains (0–11, 28–33)**. The 12 Stream and six TextWriter `CreateOwnedWriter` hops now pin the expression body `=>options.CreateCandidateWriter(output)` (no semicolon). Each `WriteRoot` body loses only `if(writerisnotInternal.Writer.FifthEditionXmlWriter)VerifyNativeName(name.Name);`. All **144 hops / 265 anchors**, **46 + 6** identities and the other **28 complete chains**, including 42–45, remain unchanged.

Before token equality, factory binding requires the actual options owner, internal instance nongeneric method, exactly one non-ref/non-optional sink parameter matching the helper's Stream/TextWriter overload, and CoreXmlWriter return. Receiver and argument bind to the helper's actual options/output parameters. Two source-only fake wrong-owner controls (one per sink) prove the same signature binds locally, then require semantic `chain: unbound or lookalike call:` rejection before token comparison. The former global factory mutation becomes two individually selected overload mutations to Stream.Null/TextWriter.Null. The registration-count mutation now covers generated-handler exclusion; the retired native-name guard mutation becomes an actual selected-edition options-argument mutation. Only the dead FrameworkNativeWriterAdapter creation filter case is removed; AsyncWriteStream, Utf8XmlStreamWriter and native async writer controls remain.

No resource, consumer/expected-warning bytes, warning-free controls or historical oracle changes. The package fixture changes only the line-584 converter assertion label to owned wording, with exactly two existing SHA-256 pins updated; its 22 success markers, negative line counts and literal byte oracles remain intact. Diagnostic contract stays **52 IL2026 + 52 IL3050 errors (104 total)**, with zero for positive/disabled roles. Source checks are not Roslyn execution, runtime acceptance or readiness approval; fresh independent review and coordinator-authorized verification remain required.

## Async owned-writer migration (AW-W1, #7)

Source HEAD: `2400a59d75781795b41b98353edef2bf9664a2ab`. Historical `sourcePins` and migration records stay intact; `migration.asyncWriterRetirement` appends the actual source pins:

| Source | Git blob |
| --- | --- |
| `src/System.Text.Xml/XmlSerializer.AsyncWrite.cs` | `ce02d979296fca626470ceae8653fff7e1c332cd` |
| `src/System.Text.Xml/Utf8XmlStreamWriter.cs` | `2bd18aff76653a169e262c631a14a9776dca7945` |
| `experiments/System.Text.Xml.Writer/FifthEditionXmlWriter.cs` | `cb925589b1cbca4797d526a14d60389dff185c0d` |

Exact changed-leaf ledger (JSON pointers relative to `route-policy.json`):

- Replace only `/serializerRoutes/{44,45}/chain/{1,2,3}/anchors/0`: six whole-body anchors for `PrepareAsyncWrite`, `CanWriteFlatCandidate`, and `WriteFlatRootAsync`.
- Add `/serializerRoutes/{44,45}/chain/4` (`VerifyAsyncMetadataBounds(string,string)`) and `/serializerRoutes/{44,45}/chain/5` (`WriteFlatRootAsync.StageAsync(Action)`), each with exactly `entry`, `anchors/0`, and null `forward` leaves. The local stage is also retained inside the exact parent body.
- Move the unchanged `Prepare(XmlSerializerOptions?)` hop from index 4 to 6 in each chain. Public entry hops, keys and forwards remain exact. Append only `/migration/asyncWriterRetirement` outside those chains.

Each writer route grows **5 → 7 hops/anchors**; the complete inventory grows **144 → 148 hops / 265 → 269 anchors**. All other **44 complete chains**, including reader and synchronous writer routes, remain unchanged. Admission pins actual metadata-name/namespace bounds and no retired converter-count/native-writer branch; selection pins the retained compact factory without the retired unrelated-converter exclusion. No consumer, expected-warning or resource changes: **46 serializer + 6 reflection** identities, DocIDs, signatures, policy and consumer bytes remain exact, requiring **52 IL2026 + 52 IL3050 errors (104)** and zero diagnostics for positive/disabled roles.

Before token equality, semantic checks bind the actual internal static nongeneric `FifthEditionXmlWriter.CreateAsyncStage(IBufferWriter<byte>,XmlSerializerOptions) -> FifthEditionXmlWriter`, its actual stage-local/options-parameter arguments, the public `Utf8XmlStreamWriter.Stage(int)` constructor and owned budget constant, and the retained internal compact constructor/actual destination/options/out-bound attribute count. Physical transport binds `Stream.WriteAsync(ReadOnlyMemory<byte>,CancellationToken) -> ValueTask` and `Stream.FlushAsync(CancellationToken) -> Task` to the actual destination/token parameters. The write's actual `Stage.WrittenMemory` receiver and two-int `Slice(offset,count)` locals bind independently; compact completion and stage reset also retain their actual receivers/tokens. `StageAsync` and metadata-bound helpers must be local source declarations. The existing partial overlay, metadata import `All`, `ignoreAccessibility`, reader and synchronous writer bindings/mutations remain; no substitute source stubs or alias/overload shortcuts are introduced. Only dead native-name, `WriterSettings`, `settings.Async`, `XmlWriter.Create` and `AsyncWriteStream` semantic branches retire.

Mutation-control ledger: **35 → 44 total** = 14 JSON controls + one consumer-overload swap + nine synchronous source controls + **17 partial-source controls (nine retained, eight added)** + one retained reader wrong-owner + one new stage-factory wrong-owner + one missing-partial control. The eight new live partial mutations replace the staged factory's actual options or sink, shrink its real stage capacity, remove the physical slice count, lose the physical write token or destination, lose the physical flush token, and bypass the root namespace-bound argument. Every literal replacement is required to match exactly once in the actual source. The harmless source-only `FakeAsyncStageFactory` has the same actual static signature/return type; its symbol must first bind to that fake owner, then fail with `chain: unbound or lookalike call:` before token equality. Existing reader and both synchronous writer wrong-owner controls remain. These are authored negative controls, not executed results.

Static source/JSON/diff checks only. No tests, build, compiler, Roslyn execution, runtime, network, commit, push or cleanup was run. Fresh independent review and coordinator-authorized gates remain required; SOURCE authorship is not execution/readiness approval.

## Route-policy inventory (issue #92)

[`route-policy.json`](route-policy.json) records the 42 existing annotated serializer signatures and six reflection-acquisition patterns separately. Each row names its consumer case, source entry, actual forwarding/preparation/engine chain, and existing RUC/RDC policy. Context, explicit metadata, stream, and span routes are not assumed to share one forwarding chain. The policy rationale is conservative: nested contracts and collection construction can reflect or require runtime code generation. This is an inventory of existing warnings, not 48 newly delivered behaviors.

`WarningConsumerBindingTests` retains the independent exact 42-method DocID census and three genuine constructor/three Instance assertions. The added checker partitions the 48 independent `expected.json` line records into 42 signatures and six acquisitions. Each serializer line's bound invocation must have the exact OriginalDefinition DocID of the source declaration selected by the inventory signature and entry. Reflection acquisitions must belong to the genuine resolver; singleton policy is read from the getter, not the property. Parsed reflection patterns also check interface/composition shape and genuine bound dispatch.

Schema 2 serializer chains are route-local hops: `entry` is the source method/type-parameter/parameter-type key; `anchors` are whitespace-free syntax tokens for local calls (including preparation, validation, forwarding and engine calls), context.Options reads and MemoryStream construction in source order; `forward` is the exact next public declaration key or null at the engine. The checker uses one parsed serializer tree and a Roslyn source overlay with explicit global usings to bind forwarding targets; it compares every hop with the checked-in chain, without a global name bag or a second overload list. Reflection chains retain their descriptive form and are checked against acquisition/composition and the local GetTypeInfo → GetTypeInfoCore forwarding expression. Source-overlay dependency diagnostics are not runtime compilation acceptance.

The clean positive inventory check runs before focused mutation controls. Controls require specific InvalidDataException invariant labels for missing/duplicate/unknown cases, stale signatures/policy, invalid entries/forwards, same-name overload swaps, wrong existing engine targets, removed preparation, and altered reflection composition. Source-side forward/engine/preparation mutations supplement inventory mutations. Source-pin HEAD remains baseline provenance, not equality with the running checkout HEAD. The existing 48 IL2026 + 48 IL3050 compiler expectations remain unchanged. These new checks have not yet run; fresh independent source review and coordinator-authorized V1/W1 remain required.

Warning-free metadata-only patterns and analyzer-disabled calibration are separate in the inventory and remain the existing controls. They do not invoke an annotated serializer and do not establish trim/AOT safety. The original 1,086-declaration-plus-forwarder inventory remains a metadata-only NotAssessed snapshot; this file does not revise its assessment.

## Shared offline CLI (#94)

The maintained entry is `stx-workflow [--root REPO] verify-warning-consumers NEW_DIR
--dotnet-root PATH --illink-analyzer PATH --core PATH --generator PATH --jq PATH
[--timeout-seconds 180]`. See the [complete invocation and provisioning rules](../../tools/stx-workflow/README.md#offline-warning-consumer-gate-94).
All five input paths are absolute, supplied local inputs; no install/restore/build/download or fallback.
Use SDK10.0.300/runtime10.0.8/refpack10.0.8/ILLink10.0.8, matching current Core/generator DLLs and
sibling PDBs, and an installed jq. The selected generator actually compiles this fixture's
GeneratedModel/GeneratedContext; no copied generated source or test-reference context is substituted.

NEW_DIR must be absent under an existing parent. It retains private HOME/CLIHOME/TMP, the explicit
`/usr/bin/env -i` allowlist, raw capture receipts, response files, independently expected source URIs,
input pins/image snapshots and pre-inspection PE/PDB/generated/SARIF output pins. Inputs and compiler
outputs are postchecked unchanged. Current exit1/noDLL is an intended-negative pass only after exact
checker acceptance; positive and disabled are separate zero-exit/DLL outcomes. Malformed, wrong-line,
wrong-ID, missing and duplicate controls must reject. Failure preserves evidence and marks dependent
stages UNRUN, without retries, deletion or replay. Pins do not authenticate inputs or prove source-to-PE
build provenance; environment clearing/group cleanup is not a sandbox.

Select W1 plus coordinator-selected V1 binding/annotation/regression and separate final build;
Rust argument/checker failure tests and a separate locked offline tool build follow production review.
D1/G1/P1/X1/B1 remain excluded absent changed guarantees. Phase1 adds only production source/docs;
these checks and native compiler outcomes remain UNRUN for that phase until separately authorized.
The older standalone recipe below remains the source of the compiler/checker profile, not a producer
to replay. No fixture, expected-location, globalconfig, route-policy or jq oracle changes are required.

These are **compile-only consumers**, not executed serializers or trimming/AOT support tests.
`NegativeConsumer.cs` extends the retained loop23 corrected47-site matrix by appending the
required generic char-span/context overload: one call to each of 42 serializer overloads, plus
six concrete/interface/composed reflection acquisitions (48 sites total). Historical loop23
remains a 47-site, 41-overload fixture; this current extension does not change its evidence. The unit
`WarningConsumerBindingTests` embeds that source and verifies actual Roslyn symbols cover the
entire current public serializer surface once, plus three genuine constructors/Instance getters.
`expected.json` independently fixes each expected diagnostic line, ID and severity.

Use matching, freshly built Release runtime/generator DLLs. Compiler: SDK10.0.300 `csc.dll`,
launched on runtime10.0.8 with roll-forward disabled. Reference every DLL in the installed
10.0.8/net10.0 reference pack and the selected Core. Use cached ILLink10.0.8's
`analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll`; do not install/download dependencies.

Create a fresh response file per case, using absolute paths and these arguments (one per line):

```text
-nologo
-target:library
-langversion:14
-nullable:enable
-warnaserror
-nostdlib+
-out:"<fresh-output>/Consumer.dll"
-errorlog:"<fresh-output>/diagnostics.sarif",version=2.1
-analyzerconfig:"<fixture>/consumer.globalconfig"
-analyzer:"<cached-ILLink>/ILLink.RoslynAnalyzer.dll"
-r:"<each-reference-pack-DLL>"
-r:"<selected-System.Text.Xml.dll>"
"<fixture>/NegativeConsumer.cs"
```

Launch with `dotnet exec --fx-version 10.0.8 --roll-forward Disable <SDK>/Roslyn/bincore/csc.dll
-noconfig @<fresh-response-file>`, under bounded once-only `stx-workflow capture`.
Negative must exit1 with no DLL and exactly 52 IL2026 + 52 IL3050 errors. Preserve the failed
compile as an intentional diagnostic check, not successful runtime execution.

For positive, select `PositiveConsumer.cs` and also pass the actual selected current XML generator
as `-analyzer:"<selected-generator-DLL>"`. It defines its own generated model/context, with no
test-assembly reference. Interface/manual/composition/generated metadata lookup and reader/freeze
calls must emit no error/warning diagnostics, exit0 and produce a DLL. They do not call the always-
annotated serializer. For the calibration build, compile NegativeConsumer without either analyzer;
expect zero diagnostics/exit0. Warning absence there is not safety.

Validate every SARIF with jq (installed verification tool, not a library dependency):

```sh
rtk proxy jq -e --slurpfile expected <fixture>/expected.json \
  --arg role current --arg uri <absolute-source-SARIF-URI> \
  -f <fixture>/check-consumer.jq <fresh-output>/diagnostics.sarif
```

Roles: `current`, `positive`, `analysis-disabled`. The checker requires the supported SARIF2.1
shape and rejects malformed results, unexpected source URIs, locations, diagnostic IDs/severity
or missing/extra errors. Retain malformed and mismatched-location negative checks; do not infer
acceptance from aggregate counts or compiler stdout alone. Source/PE/tool hashes and generated
response files belong in the capture evidence. Local byte consistency is not authenticated build
attestation. Broader #14 policy/ABI, global reflection-disable and runtime publish-and-run gates
remain separate; no historical #16 comparison is involved.

## Derived registration search in WriteRoot

The object binding allocation change uses the source at `799c49382490230f84629243ec4235ec87901595`.
For routes 0–11, 28–33 and 46–51, only the final `WriteRoot` anchor replaces
`rootInfo.DerivedTypes!.FirstOrDefault(p=>p.Value.Type==value.GetType())`
with `FindDerivedContract(rootInfo,value.GetType())`. Each chain adds the helper's
whole body as its final hop. The semantic check requires a serializer method.
Mutation tests replace the runtime type argument and invert the type comparison.
First match and the default pair on no match preserve the allowlist contract.
This takes 194 hops and 416 anchors to 218 and 440. The other 61 serializer
chains, six reflection rows, warning attributes, caller locations, expected
diagnostics and consumer source files are unchanged.
