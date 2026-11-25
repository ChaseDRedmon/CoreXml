# Actual consumer compiler diagnostics (#14)

## Additive async warning migration (#14 comment 7172807163)

At base `159286d1e69fe9d2344c5877024d1d21947118ed`, the live contract is **46 serializer routes + 6 reflection acquisitions = 52 sites**, requiring **52 IL2026 + 52 IL3050 errors (104 total)**. Positive and analysis-disabled roles still require zero diagnostics. The standalone recipe and shared CLI use the additively extended `expected.json` and unchanged exact jq checker; aggregate counts alone are not acceptance.

NegativeConsumer lines 1–58, all 48 old expected records, all 42 old route chains, reflection patterns, warning-free controls and baseline provenance are retained. Lines 59–62 append four literal signature/source-file/DocID records. The binding overlay parses all four partial source files together and selects direct serializer members. Async chains bind preparation, reader setup, scalar reads and write engines; enumeration also checks construction, GetAsyncEnumerator, MoveNextAsync, MoveCore and Content. Source mutations cover async preparation/setup, deferred movement/scalar calls and explicit metadata loss. Historical loop23 remains 41+6=47, and the corrected pre-async oracle remains 42+6=48; neither is relabeled.

The migration is source-only pending fresh independent review and coordinator-authorized combined V1/W1 regression and separate build. No new compiler, trim or AOT execution result is claimed. Older phase notes below describe their original 42/48 inputs, not the current recipe.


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
