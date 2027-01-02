# Local engineering workflow

Current repository baseline: SDK **`11.0.101`** (`latestPatch` roll-forward in `global.json`) + `.NET 10.0.405` (`10.0.16`) reference pack, targeting **`net10.0;net11.0`** across **52 `src/*` projects** (**51 packable NuGet packages**: 50 on `net10.0`, all 51 including `net11.0`-only `CoreXml.Compression` on `net11.0`), `CoreXml.slnx` (**112** explicit projects with `0` out-of-solution references; solution configurations `Debug`, `Release`, `LibrariesDebug`, and `LibrariesRelease`), `CoreXml.Libraries.slnx` (**53** projects: all 52 `src/*` libraries + `CoreXml.InternalAnalyzers`), `CoreXml.CoreWCF.slnx` (**15** explicit entries), `CoreXml.Benchmarks.slnx` (**27** explicit entries), and `CoreXml.Samples.slnx` (**6** runnable sample projects). Zero `#if NET*` preprocessor blocks are permitted in `src/` (enforced via `.net10.cs`/`.net11.cs` suffix routing in `Directory.Build.targets`).

*(Historical note: the `Supported harness` table below preserves the Nov 2026 (`2026-11-25`, `a8c860d3`) initial Pi trial setup record.)* This is a tooling/compatibility record, not a second backlog or a product acceptance result. GitHub Issues and Milestones own task status and milestone dependencies; [CONFORMANCE.md](CONFORMANCE.md) and [BENCHMARKS.md](BENCHMARKS.md) record conformance and performance evidence. [Project instructions](../AGENTS.md) apply to isolated worktrees as well as the original checkout.

## Supported harness (Nov 2026 Initial Pi Setup Record)

Use the existing Pi installation, not a second orchestrator. The locally installed baseline (Nov 2026 snapshot at `a8c860d3` when `CoreXml` had 7 projects and targeted SDK `10.0.300`) was retained without upgrades, credential changes, new hooks or new packages:

| Component | Observed installed version / check |
|---|---|
| [Pi](https://github.com/earendil-works/pi/releases/tag/v1.6.0) | 1.6.0; Node 26.13.1; `pi --version`, `pi list`, `pi --offline --list-models gpt-6` succeeded. The existing goal-loop and subagent tools were callable in the live session. |
| Local extensions and skills | Existing `goal-loop.ts`, `subagent/`, Fast mode/status, coding MCP, token-rate and Ponytail review extension; autonomous-delivery skill and the existing Ponytail package (`git:github.com/DietrichGebert/ponytail@v4.10.0`). Active skill discovery and bounded role dispatch observed. |
| Models | Catalog included `openai-codex/gpt-6-luna`, `gpt-6.1-sol`, `gpt-6.2-sol` and other Codex/Hugging Face entries. Availability is not evidence of quality, cost or successful execution of every model. Keep the established explicit `stx-pilot-researcher` (Codex Luna/low), `stx-pilot-sol-worker` and `stx-pilot-reviewer` (Codex 6.1 Sol/medium) roles. Separate coordinator planning and fresh evaluators; the small researcher smoke read the pinned SDK and initial acceptance criteria from a new worktree. Previous exact-route delivery receipts remain the acceptance evidence, not merely the catalog. |
| MCP | Passenger and Microsoft Learn tools actually discoverable, plus an unrelated Home Assistant MCP server (not used for engineering). Passenger `workspace` returned the seven-project .NET solution, trusted original folder and ready language server. It correctly rejected the external feature worktree. |
| Navigation | `graphifyy` 0.9.63 installed as a uv tool; Graphify CLI code-only extraction and query passed. C# LS 0.23.0 and Roslyn language server 5.9.0-1.26303.1 installed as .NET tools; version commands passed. |
| Build | SDK 10.0.300 selected by `global.json`; Microsoft.NETCore.App and Microsoft.AspNetCore.App 10.0.8 installed. Other installed bands remain untouched. `dotnet --help` lists restore/build/test/pack/publish. |
| Git/verification/profiling | Git 2.56.1, GitHub CLI 2.104.0, Rust/Cargo 1.93.1, clang available, dotnet-dump 9.0.661903 and ilspycmd 9.1.0.7988 installed. Existing benchmark project and Rust `stx-workflow` available; the latter printed its usage (exit 1 for `--help`, not a gate result). `perf` not on PATH; no new profiler needed for this setup. |

Read-only GitHub access verified the repository main branch and baseline state. No new GitHub task system or credentials needed. Existing Pi configuration is user-local; use the supported `pi list`, `pi --offline --list-models` and `/reload` or fresh invocation when configuration changes. Do not change the active session or trust unrelated project resources merely to test discovery. A fresh bounded subagent invocation from the setup worktree succeeded; no restart of the delivery session was needed.

### External framework compatibility decision

Current official releases/docs were inspected, including package/peer requirements. Observations are release versions, not a claim that all package registries were tested. No additional workflow package was installed.

| Project | Official evidence and decision |
|---|---|
| [Pi v1.6.0](https://github.com/earendil-works/pi/releases/tag/v1.6.0) | Retain current harness (Node >=22.19). Existing supported extensions, Agent Skills and CLI suffice. |
| [GSD-Pi v1.23.0](https://github.com/open-gsd/gsd-pi/releases/tag/v1.23.0) | Separate `gsd` agent distribution with its own state/Git automation; not a drop-in Pi extension. Node >=22.18. Keep Pi and the equivalent bounded workflow. |
| [Pi Goal v0.3.1](https://github.com/code-yeongyu/pi-goal/releases/tag/v0.3.1) | Actual Pi extension, wildcard host peer but development against Pi 0.87.1. No verified 1.6.0 compatibility; existing goal loop avoids two continuation engines. |
| [BMAD v6.12.4](https://github.com/bmad-code-org/BMAD-METHOD/releases/tag/v6.12.4) | Stable workflow/skills installer (Node 20.12+, Python 3.10+, uv); default branch V7 preview. Borrow its requirement/design/acceptance separation, not another orchestration layer. |
| [OpenSpec v2.2.0](https://github.com/Fission-AI/OpenSpec/releases/tag/v2.2.0) | Spec CLI with [explicit Pi skills/prompts](https://github.com/Fission-AI/OpenSpec/blob/main/docs/supported-tools.md), Node >=22.20. Existing issue contracts and architectural decisions cover its useful practices. |
| [Spec Kit v1.4.4](https://github.com/github/spec-kit/releases/tag/v1.4.4) | Python 3.11+/uv CLI, [Pi integration](https://github.com/github/spec-kit/blob/main/docs/integrations/pi.md) dispatches `pi -p`. It would add speculative scaffolding and a parallel state/dispatch system; do not install alongside the established roles. |

If a real gap arises, read the selected release's official install/compatibility documentation, pin the version, review executable resources and use project-local configuration where appropriate. Do not install competing orchestrators, replace working provider configuration or enable telemetry/paid labeling just to satisfy a tool list.

## Operate and resume (only when requested)

- In Pi, `/goal status`, `/goal start <1-100> <goal>`, `/goal stop`, and `/goal resume <1-100>` are supported by the existing local `goal-loop.ts`. An interrupted/reloaded historical active goal restores paused; explicit resume starts a new bounded iteration budget. Completion is a model claim, requiring independent evidence. These commands do not create an external always-on service.
- Use exact named roles through `subagent` (project ceiling: three concurrent children, or the loaded limit if lower; at most two writers). This is a ceiling, not a dispatch target: use the coordinator for routine work, specialists for specific uncertainties, disjoint writers where useful and fresh review for material changes. Do not automatically substitute a different model or tier if the requested model cannot resolve. Record actual receipts; self-reported model/effort may be unknown.
- On this host `/plan` toggles closure planning at idle; `pi --plan` starts or restores with planning enabled even if a historical entry disabled it. Planning restricts model tool calls to read/list/search; it is not an OS sandbox for user commands or other extensions. Exit with `/plan`; it never resumes a paused goal. Reload local extension changes only at an idle boundary. Write decisions to the existing checkpoint after leaving planning mode.
- Launch the goal loop on this host with `pi --goal-checkpoint /tmp/stx-active-checkpoint.json` to read the trial at active turn boundaries. Two consecutive unchanged criterion statuses inject a replan instruction before dispatch; a missing or malformed trial pauses the loop in planning mode. This is a routing reminder, not independent acceptance or a process scheduler.
- Record the next three product batches, including batches that accept zero criteria, using `tools/stx-workflow/record-batch.py`. Use actual elapsed wall time and review/redo counts, not estimates. If evidence is missing, leave the record pending rather than inventing numbers. At the third record compare the outcomes and bottlenecks; do not renew the trial or change routing automatically.
- Reconcile the active checkpoint, actual remote main and existing worktrees before effects. Use `/tmp/stx-active-checkpoint.json` on this host for the existing handoff; it points to exact local worktrees/evidence, not a competing backlog. Preserve completed and failed evidence. Commit before provenance-sensitive stamped package gates; a tested tree is not necessarily a merge-stamped package. Use normal expected-head merges only after independent exact-head acceptance.

### Read-only navigation

Graphify indexes only a designated source tree in a fresh output directory. The smoke used the clean M3 `src` tree: 13 code files, extractor output 449 nodes/1052 edges; the query loaded a graph with 463 nodes and found 40 nearby nodes for `ScalarConstructor`. The difference reflects what each command reported; this is not an authoritative semantic reference graph. No semantic LLM extraction or external labeling was used. Commands for a new run, with `WORKTREE` an existing intended checkout, `INDEX_DIR` a fresh absolute private evidence directory, and `GRAPHIFY` the absolute installed executable:

```sh
rtk proxy mkdir -m 700 "$INDEX_DIR"
rtk proxy env -i HOME="$INDEX_DIR" PATH=/usr/bin:/bin LANG=C.UTF-8 "$GRAPHIFY" extract "$WORKTREE/src" --code-only --no-cluster --out "$INDEX_DIR"
rtk proxy env -i HOME="$INDEX_DIR" PATH=/usr/bin:/bin LANG=C.UTF-8 "$GRAPHIFY" query 'ScalarConstructor' --graph "$INDEX_DIR/graphify-out/graph.json" --budget 1000
```

Prefer Passenger symbol/definition/usages and targeted diagnostics within an authorized open folder. Its external-worktree access rejection is a real limitation; do not request full access or trust a folder without authorization. Use the installed C# LS/Roslyn tools where an authorized workspace/client is available, or read-only targeted source tracing otherwise. The language server binaries' version checks do not establish a second connected LSP client. No editor change or trust override was made.

### Compiler-host and hosted support row (historical `.NET 10.0.300` baseline)

> **Note:** Subsequently (`.NET 11` multi-targeting, documented below), `global.json` moved to SDK `11.0.100` (`net10.0;net11.0` runtime packages) and `CoreXml.SourceGeneration` moved to `Microsoft.CodeAnalysis.CSharp` `5.3.0` (`net10.0`) so it loads across both `.NET 10.0.300` (Roslyn `5.6`) and `.NET 11.0.100` (Roslyn `5.12`) compiler hosts. The record below is retained as the historical `.NET 10.0.300` baseline.

Historically, the generator and generator tests referenced `Microsoft.CodeAnalysis.dll` and
`Microsoft.CodeAnalysis.CSharp.dll` from `$(MSBuildSDKsPath)/../Roslyn/bincore`,
not an independently selected NuGet compiler. SDK selection therefore mattered:
`global.json` requested 10.0.300 with `latestPatch` roll-forward. Record the
actually selected patch, not just the requested version or latest installed SDK.

| Host row | Support / evidence boundary |
|---|---|
| Local Linux x64, SDK 10.0.300 / Roslyn 5.6, net10.0 | Existing bounded compiler-host acceptance (tracked in GitHub Milestones/Issues); not universal host compatibility. |
| GitHub-hosted `ubuntu-latest`, selected SDK from `global.json`, net10.0, Release/Debug | Configured manual row in [ci.yml](../.github/workflows/ci.yml), **not hosted execution evidence**. The moving image label is not an OS version pin. Actual runner OS/architecture, image OS/version, kernel, selected SDK, compiler version and compiler assembly SHA-256 identities are logged per job before existing checks. |
| SDK 10.0.108 / Roslyn 5.0 | Existing analyzer rejection; not a supported alternative and not proof of a universal compiler minimum. |
| Windows/macOS, other SDK/compiler bands or TFMs, Visual Studio/Rider/other IDE hosts | Not verified by this row; no additional matrix or IDE compatibility claim. |

The identity step resolves exactly one installed SDK entry matching
`dotnet --version`, then runs that SDK's `Roslyn/bincore/csc.dll -version` and
hashes that same `csc.dll`, `Microsoft.CodeAnalysis.dll` and
`Microsoft.CodeAnalysis.CSharp.dll`. Missing/ambiguous SDK resolution or missing
compiler files fails the step; no newest-installed or alternate-compiler fallback.
It logs only allowlisted runner/image fields and tool identities, not an
environment dump, private profiles, credentials or tokens. These identities are
not dependency closure, source-to-binary authentication, runtime execution,
packaged analyzer acceptance, trim/AOT or IDE verification.

The workflow remains `workflow_dispatch` only, `contents: read`, checkout without
persisted credentials, and the existing Release/Debug configuration matrix. This
source-only change does not dispatch it, add host rows, authorize hosted spending
or establish a successful run. Actual checks and their acceptance still require
separate authorization and matching retained evidence (see historical verification gate).

### Pinned audit reference-pack provisioning blocker

Hosted Debug run `45710334319` at exact head
`e46b2e23b34f8f6d52a60c9b81661badc334cbf4` failed nine tests at the shared
`Auditor.LoadReferences` pack validation boundary. Both `ParserAuditTests` and
`ApiInventoryTests` derive the pack directory from the executing runtime root,
then select the pinned `10.0.8/ref/net10.0`; SDK version selection alone does not
establish that this directory contains the approved bytes.

The unchanged `reference-pins.json` pins manifest SHA-256
`ea0f100b49442f82548173510391aae9672f9cd6dbd40185f3d8f87c5f7209ba`
and 167 DLL hashes. The local pack matches all of these pins. An independently
downloaded official Linux x64 SDK 10.0.300 archive matches the official release
metadata SHA-512
`a0c404c1a2f85d70e32392ce297eb388c0310c519521b538a031a895469444c67f347d4f9ca1f8441f525967a89c9b75e2cd1676da486f95118cf4025c38d904`.
Its 10.0.8 reference pack and the official NuGet
`Microsoft.NETCore.App.Ref/10.0.8` agree with one another, but **all 167 DLL
hashes differ from the approved pins**. Their manifest SHA-256 is
`3005d7c9f475c5e46e84779fe5c151f01d752642e73bdfd3734e2ff8dd45ff85`.
The manifests differ only in CRLF/LF line endings; the DLL differences do not.
`LoadReferences` hashes raw bytes, with no XML serialization or culture-dependent
manifest derivation. Normalizing the manifest alone would therefore only expose
the subsequent DLL rejection, not fix provisioning.

Do not replace the pins, normalize installed pack files, or substitute another
pack on this evidence. The missing input is the original approved pack's
reviewable official distribution/provenance and independently authenticated
archive digest. Once identified, provisioning must validate the full DLL
inventory, manifest and every existing DLL pin before use. The hosted log does
not retain individual pack hashes, so the archive comparison is a reproduction
of the downloaded SDK input, not direct authentication of hosted filesystem
bytes. No successful hosted rerun or .NET verification is established here.

### Additive official hosted audit profile

The blocker above is retained historical evidence, not permission to replace the
local pins. The hosted workflow now explicitly sets
`STX_XML_AUDIT_REFERENCE_PROFILE=official-sdk-10.0.405-linux-x64` at job scope.
Absent that variable, or with the exact value `local`, the pinned
`reference-pins.json` (`10.0.16`) remains selected. Every other value (including empty,
whitespace or different casing) rejects; there is no auto-detection or fallback.
Set the variable before the process first uses `Auditor.ReferencePack`; selection
is latched once per process. Loader validation, parser/API reports, both test
reference-directory helpers and temporary-pack copy/delete helpers all use that
same selected record. No test-helper override or path-based profile inference is
introduced.

The official profile resource
`tools/XmlParserAudit/reference-pins-official-sdk-10.0.405-linux-x64.json`
records exactly 167 sorted DLL names/SHA-256 hashes and the SHA-256 of the **raw**
`packs/Microsoft.NETCore.App.Ref/10.0.16/data/FrameworkList.xml` bytes (matching the local `10.0.16` NuGet cache byte-for-byte; it replaces the historical `official-sdk-10.0.300-linux-x64` / `10.0.8` resource). Historical `10.0.300` provenance:

- SDK URL: <https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.300/dotnet-sdk-10.0.300-linux-x64.tar.gz>.
- Release metadata URL: <https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json>;
  retained locally as `releases-10.json` alongside `sdk-10.0.300.tar.gz` during host-pack verification.
- Archive SHA-512, checked against the unique SDK `10.0.300` / `linux-x64`
  release metadata entry before reading pack bytes:
  `a0c404c1a2f85d70e32392ce297eb388c0310c519521b538a031a895469444c67f347d4f9ca1f8441f525967a89c9b75e2cd1676da486f95118cf4025c38d904`.
- Raw manifest SHA-256:
  `3005d7c9f475c5e46e84779fe5c151f01d752642e73bdfd3734e2ff8dd45ff85`.

The source audit hashes each archived `ref/net10.0/*.dll` without extracting,
rewriting or executing it, checks the full filename inventory against the local
167-name inventory, and records each whole-file SHA-256. All 167 official DLL
hashes differ from the local pins. The retained `comparison.json` additionally
records the SDK/NuGet comparison described above; that corroboration is not the
archive authentication step. At use, the loader requires exact selected DLL
inventory, raw manifest hash and every DLL hash, even for temporary packs. A
mixed local/official pack rejects; neither profile accepts the union of pins.

Reports retain their existing schema and embed the complete selected pin record
(including the API inventory's selected System.Text.Json target pin). Declared
API inventory semantics, NotAssessed classifications and historical reports are
unchanged. Archive authentication establishes these selected distribution bytes,
not source-to-binary provenance, metadata-surface equivalence, original local-pack
provenance or authentication of the failed hosted run's filesystem.

With the authenticated official SDK, the 21 focused parser-audit and API-inventory
cases passed in both Release and Debug. Both profiles produced the same 1,086
recorded declaration payloads and separate forwarder as the checked-in inventory;
the provenance fields intentionally differ. Mixed packs and unknown profile names
were rejected without producing reports. These local checks do not replace a
successful hosted run on the corrected PR head.

### Build, package and measurement

Start from `CoreXml.slnx`, [workflow CLI instructions](../tools/stx-workflow/README.md), [conformance guide](CONFORMANCE.md), and [benchmarks overview](BENCHMARKS.md). Actual checks are selected per contract and performed only in the final gate. Preserve exact source/PE bindings, current matching local packages, independent expected warnings, literal output and real full-trim/NativeAOT execution if selected. Run regression before a separate solution build. Benchmark actual repeatable warm/cold equivalent-XML runs, not only capability/help probes. No builds, tests, package publication, deployment, benchmarks or new library gate were run for this tooling setup. Prior successful delivery and finite deployment receipts remain separate historical product evidence.

### Target framework policy, `.NET 11` Runtime Async, PublicApiAnalyzers, and packaging hygiene

- **Target Framework Policy & `.NET 11` Runtime Async:**
  - `global.json` pins `.NET 11.0.101` SDK (`rollForward: latestPatch`, Roslyn `5.12.0-1.26569.104`) while preserving full `net10.0` runtime (`10.0.16`) and `.NET 10.0.405` SDK consumer compatibility.
  - All **49** shipping runtime libraries multi-target **`net10.0;net11.0`** in the same versioned `.nupkg` (48 dual-TFM libraries, plus `CoreXml.Compression`, which targets **`net11.0`** only). Together with `CoreXml.SourceGeneration` (`net10.0` analyzer) and `CoreXml.CodeFixes` (`netstandard2.0`, packed under `PackageId=CoreXml.Analyzers`; `CoreXml.Analyzers.csproj` has `IsPackable=false`), the 52 `src/*` projects produce **51 packable NuGet packages** (50 apply on `net10.0`, all 51 on `net11.0`).
  - [Directory.Build.targets](../Directory.Build.targets) centrally appends `runtime-async=on` to `<Features>` for C# projects (`.csproj`) targeting `net11.0`+ when `'$(UseRuntimeAsync)' != 'false'` (with no `<EnablePreviewFeatures>` or removed `DOTNET_RuntimeAsync` env switches); `CoreXml.Compression` defaults `UseRuntimeAsync=false` to retain pooled compiler state machines (pass `-p:UseRuntimeAsync=true` for A/B builds, or `-p:UseRuntimeAsync=false` to disable globally). In the runtime-async measurement of `CoreXml.dll` (`net11.0`), `117` eligible async methods emit `MethodImplAttributes.Async` (`0x2000`) with `0` compiler `AsyncStateMachineAttribute` structs; `async IAsyncEnumerable<T>` iterators in `CoreXml.Http` remain compiler-lowered by design.
  - `CoreXml.SourceGeneration` remains `net10.0` (analyzer-only under `analyzers/dotnet/cs/`) and references `Microsoft.CodeAnalysis.CSharp` `5.3.0` (`PrivateAssets="all"`, `EnforceExtendedAnalyzerRules=true`, `AnalyzerReleases.*.md`) so the packed generator loads cleanly into both `.NET 10.0.405` (Roslyn `5.9.0`) and `.NET 11.0.101` (Roslyn `5.12.0`) compiler hosts.
  - `.NET 8` and `.NET 9` remain intentionally unsupported because the runtime relies directly on `.NET 9`/`.NET 10` APIs (`System.Threading.Lock`, `Dictionary<K, V>.GetAlternateLookup<ReadOnlySpan<byte>>`, C# 14).
  - Note two `.NET 11` platform changes verified in the test suite: `Convert.FromBase64String` now delegates to `Base64.DecodeFromChars` (rejecting non-zero unused Base64 pad bits per RFC 4648 §3.5), and `ConcurrentDictionary<,>` moved into `System.Private.CoreLib.dll`.
- **Public API Freeze (`Microsoft.CodeAnalysis.PublicApiAnalyzers` 5.6.0):** All **49** runtime libraries carry `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` with `RS0016`/`RS0017`/`RS0022`/`RS0024`/`RS0025`/`RS0036`/`RS0037` enforced as errors under `TreatWarningsAsErrors=true` (`RS0026`/`RS0027` are disabled in `.editorconfig` to preserve `System.Text.Json`-parity optional-parameter overloads). Across the repository, **15,324** shipped API symbol lines (including **3,063** in `src/CoreXml/PublicAPI.Shipped.txt`) are locked in `PublicAPI.Shipped.txt` (with `0.5.0` additions staged in `PublicAPI.Unshipped.txt` until release cut), and **159** analyzer/generator rules (`147 CXML*` + `12 CXMLG*`, with `CXMLG012` staged in `AnalyzerReleases.Unshipped.md` until release cut) are tracked in `AnalyzerReleases.*.md`. Before cutting each release, promote entries from `PublicAPI.Unshipped.txt` to `PublicAPI.Shipped.txt` (and `AnalyzerReleases.Unshipped.md` to `AnalyzerReleases.Shipped.md`) so breaking removals (`RS0017`) fail compilation.
- **Strong-Name Assembly Signing (`0.2.0`):** All 51 packable packages are strong-name signed with the repository's 2048-bit RSA key (`CoreXml.snk`, `PublicKeyToken=cb1b1974a756f606`, `<SignAssembly>true</SignAssembly>`), with strong-named `<InternalsVisibleTo>` keys across test/friend projects (`0` `CS8002` suppressions) and MSBuild target `VerifyStrongNameInSrc` enforcing signing across `src/`.
- **Compile-Time Memory-Safety & Failure-Path Gates (`0.2.0`–`0.5.0`):** Production projects under `src/` build with `<AllowUnsafeBlocks>false</AllowUnsafeBlocks>` (verified by `VerifyNoUnsafeBlocksInSrc`), C# 12 `[InlineArray]` `ref struct` stack buffers (`StackBufferN<T>`) replacing `stackalloc`, `ZeroingArrayPool` (`CryptographicOperations.ZeroMemory` over full `byte[]` or `char[]` before `ArrayPool<T>.Return(..., clearArray: false)`) & `XmlZeroingMemoryPool.Shared` (`zeroBuffersOnDispose = true` by default), `BannedApiAnalyzers` (`RS0030` blocking `MemoryPool<T>.Shared`, `Unsafe.*`, `GC.AllocateUninitializedArray`, `Marshal`/`GCHandle`/`NativeMemory`, unsafe `MemoryMarshal`/`CollectionsMarshal`, and `Vector*.*Unsafe`), and internal compile-time analyzer `tools/CoreXml.InternalAnalyzers` (`CXMS001` `clearArray: true` everywhere except the sole audited `CoreXml.Internal.ZeroingArrayPool` helper in assembly `CoreXml` which invokes `CryptographicOperations.ZeroMemory` on full `byte[]`/`char[]` before `Return(..., clearArray: false)`, `CXMS002` no `stackalloc`, `CXMS003` no constant-`false` `zeroBuffersOnDispose`, `CXMS004` explicit `TimeSpan` timeouts on `Regex` calls, `CXMS005` deterministic pooled-resource disposal in `finally` blocks, `CXMS006` clear/swap mutable array fields before pool return, `CXMS007` catch `InvalidDataException` alongside `IOException` around ZIP/deflate, `CXMS008` isolate multi-resource disposal with `try/finally`, `CXMS009` guard sequential pooled rentals with `try/finally` or `using`, `CXMS010` no raw caught-exception message interpolation into thrown exceptions, plus `CA2213`).
- **Compiler Helpers & XML Documentation:** All `CoreXml.Internal.*` source-generator helper types are annotated with `[EditorBrowsable(EditorBrowsableState.Never)]`. Missing XML documentation warnings (`CS1591`) are enforced on **48 of the 49** runtime packages; `src/CoreXml/CoreXml.csproj` retains `<NoWarn>$(NoWarn);CS1591</NoWarn>` pending a dedicated core XML doc pass before `1.0`.
- **Deterministic SourceLink & Symbols:** `Directory.Build.props` enables `<Deterministic>true</Deterministic>`, `<PublishRepositoryUrl>true</PublishRepositoryUrl>`, `<EmbedUntrackedSources>true</EmbedUntrackedSources>`, and `<ContinuousIntegrationBuild Condition="'$(CI)' == 'true'">true</ContinuousIntegrationBuild>` using the built-in `.NET 10`+ SDK SourceLink support. All **49** runtime packages emit `.snupkg` symbol packages and `.xml` documentation files; `CoreXml.SourceGeneration` (`net10.0`) and `CoreXml.Analyzers` (`netstandard2.0`) pack exclusively under `analyzers/dotnet/cs/` with no `lib/` payload.
- **Zero-`#if` Multi-Targeting Layout:**
  - [Directory.Build.targets](../Directory.Build.targets) routes file-suffixed partials centrally across all projects: `**/*.net11.cs` compiles only when `IsTargetFrameworkCompatible('$(TargetFramework)', 'net11.0')` (`net11.0` and future `net12.0+`), and `**/*.net10.cs` compiles only on pre-`net11.0` targets (`net10.0`). `VerifyNoMismatchedTfmSources` fails `CoreCompile` loudly if any mismatched file ever leaks into `@(Compile)`.
  - Production libraries under `src/` MUST NOT use `#if NET*` preprocessor directives (enforced by `PlatformMultiTargetingLayoutTests.Source_libraries_contain_no_tfm_preprocessor_directives`). Instead, place TFM-divergent behavior in thin, contract-checked `internal static partial class` shims under `src/CoreXml/Internal/Platform/` (e.g., `PlatformCapabilities.{cs,net10.cs,net11.cs}`, `StreamCompat.{cs,net10.cs,net11.cs}`, `UnionCompat.{cs,net10.cs,net11.cs}`, `ClosedHierarchyCompat.{cs,net10.cs,net11.cs}`, future `NumericCompat.*`) so shared serializer/reader/writer paths remain linear C# with full RyuJIT/NativeAOT inlining and constant folding (using `partial` properties with `[MethodImpl(MethodImplOptions.AggressiveInlining)]` instead of `const bool` so shared callers avoid `CS0162`).
  - Keep core public API surfaces identical across `net10.0` and `net11.0` whenever possible. When a genuinely `net11.0`-exclusive public API is required (e.g. a `.NET 11`-only BCL type), place those entries under `PublicAPI/net11.0/PublicAPI.{Shipped,Unshipped}.txt`, which `Directory.Build.targets` attaches automatically on `net11.0`.
  - Whole `.NET 11`-only subsystems (such as `CoreXml.Compression` / ZSTD) ship as dedicated `net11.0`-only packages rather than `#if`-guarded stubs inside `CoreXml`.
  - `CoreXml.SourceGeneration` remains single-targeted at `net10.0` and detects target compilation capabilities at generation time via Roslyn `Compilation.GetTypeByMetadataName(...)` / `LanguageVersion`.
- **C# 15 Unions & F# Discriminated Unions:**
  - **C# 15 unions (`net11.0`):** Both standard `public union Name(Case1, Case2)` (`[Union]` + `IUnion`) and custom boxing-free `[Union]` structs (`HasValue` + `TryGetValue(out TCase)` + `Value`) are supported in reflection mode and Roslyn source generation (`[XmlSerializable]` emitting AOT-safe `XmlTypeInfo.CreateUnion<T>`, zero reflection fallback, verified under `PublishTrimmed=true` and `PublishAot=true` in `tests/CoreXml.PublishSmoke/AotGate.csproj`). Ambiguous case XML expanded names or discriminator tokens without an explicit `XmlUnionTypeClassifier` fail compilation with `CXMLG006`.
  - **Manual AOT unions (`net10.0` & `net11.0`):** `XmlTypeInfo.CreateUnion<T>(...)` provides a trim-safe and NativeAOT-safe contract builder on both `net10.0` and `net11.0`, with 4-tier classifier precedence (`WithUnionClassifier` > `[XmlUnion(TypeClassifier = ...)]` / metadata factory > `XmlSerializerOptions.UnionClassifiers` > built-in `Tagged` / `DiscriminatorAttribute`).
  - **F# discriminated unions (`net10.0` & `net11.0`, reflection-only baseline):** Class and `[<Struct>]` F# discriminated unions (including nullary, single-case, multi-field named/unnamed tuples, generic, and recursive DUs) are supported via late-bound reflection over `Microsoft.FSharp.Reflection.FSharpType`/`FSharpValue` with **zero compile-time `FSharp.Core` dependency**, verified by `tests/CoreXml.FSharp.Tests`.
  - **Documented exclusions:**
    - F# discriminated unions are **reflection-only** (not trim-safe or NativeAOT-safe, matching `System.Text.Json` 11's F# reflection proxy boundary) and do not support `XmlUnionRepresentation.Unwrapped` (use `Tagged` or `DiscriminatorAttribute`).
    - Collection union cases and nested union cases require `XmlUnionRepresentation.Tagged` (rejected under `DiscriminatorAttribute`).
    - Open generic unions cannot be serialized directly; register or serialize closed generic instantiations (e.g., `Result<Order, Error>`).
    - Async union deserialization (`DeserializeAsync(Stream/PipeReader)`) buffers up to `MaxCharactersInDocument` before replaying through the unified union reader (custom classifiers inspect the union element's attributes and direct child elements before case dispatch).
- **Closed Hierarchy Polymorphism & Open Generic Derived Types:**
  - **Pinned upstream contract (`.NET 11.0.0` GA / C# 15):** C# 15 `closed` classes emit `[System.Runtime.CompilerServices.IsClosedTypeAttribute(DerivedTypes = ...)]`. Runtime inspection lives in `ClosedHierarchyCompat.{cs,net10.cs,net11.cs}` (inspecting `CustomAttributeData` on `net11.0` with zero `#if NET*` directives in `src/`). `CoreXml.SourceGeneration` stays pinned to `Microsoft.CodeAnalysis.CSharp 5.3.0` (`net10.0`) and probes Roslyn `5.12` `ITypeSymbol.IsClosed` + `ITypeSymbol.GetClosedDerivedTypeInfo(CancellationToken)` reflectively (falling back to PE `[IsClosedTypeAttribute]` metadata).
  - **Opt-in & explicit-override authority:** Closed hierarchy discovery is disabled by default. Opt in per type with `[XmlPolymorphic(InferClosedTypePolymorphism = true)]` or globally with `XmlSerializerOptions.InferClosedTypePolymorphism = true` / `[XmlSourceGenerationOptions(InferClosedTypePolymorphism = true)]`; opt out per type with `[XmlPolymorphic(InferClosedTypePolymorphism = false)]`. Explicit `[XmlDerivedType]` or `[XmlInclude]` registrations **replace** (never extend) closed-hierarchy inference. Existing `WithDerivedTypes` allowlist authority (`{urn:system-text-xml:polymorphism:v1}type` or `UseXsiTypeDiscriminator` `xsi:type`) is preserved and unknown runtime derived types are always rejected.
  - **Deterministic XML discriminator mapping:** Explicit `[XmlDerivedType(..., "token")]` > `[XmlRoot("...")]` > `XmlNameCharacters.EncodeLocalName(NameWithoutGenericArity)` (stripping generic arity `` `N `` for default discriminator tokens while preserving existing `RootName` `EncodeLocalName(MetadataName)` compatibility).
  - **Open generic derived type binding (`net10.0` & `net11.0`):** Both reflection (`OpenGenericDerivedTypeBinder`) and Roslyn source generation unify open generic `[XmlDerivedType]`, `[XmlInclude]`, and C# 15 closed-hierarchy derived definitions against closed polymorphic base classes and interfaces (direct, reordered, partially concrete, nested generic, array, multi-level generic inheritance, and generic interfaces) and verify all generic constraints (`class`, `struct`, `notnull`, `unmanaged`, `new()`, base/interface, and cross-parameter constraints).
  - **Diagnostics (`CXMLG007`–`CXMLG009`):** `CXMLG007` (error) reports invalid closed-hierarchy opt-in (non-closed type, duplicate inferred discriminator tokens, non-closed abstract descendants, inaccessible inferred descendants); `CXMLG008` (warning) reports redundant per-type `InferClosedTypePolymorphism = true` when explicit `[XmlDerivedType]`/`[XmlInclude]` attributes replace inference; `CXMLG009` (error) reports open generic derived types that cannot bind unambiguously or violate generic constraints.
  - **Documented exclusions:**
    - Runtime-only `XmlSerializerOptions.InferClosedTypePolymorphism = true` never invents ungenerated derived metadata on a source-generated `XmlSerializerContext` (AOT/trimming boundary); enable `[XmlSourceGenerationOptions(InferClosedTypePolymorphism = true)]` or `[XmlPolymorphic(InferClosedTypePolymorphism = true)]` at compile time.
    - Open generic polymorphic base types cannot be serialized or registered directly; register closed generic instantiations (e.g., `[XmlSerializable(typeof(ClosedResult<int>))]`).
    - Open (non-sealed, non-closed) concrete descendants inside a closed hierarchy register only that exact descendant type; unregistered sub-descendants of an open descendant are rejected at runtime.
    - Non-closed types explicitly annotated with `[XmlPolymorphic(InferClosedTypePolymorphism = true)]` fail loudly in both reflection (`InvalidOperationException`) and source generation (`CXMLG007`).
- **Expanded Generated Contracts & Strongly Typed Metadata:**
  - **Pinned upstream contract (`.NET 11.0.0` GA):** Mirrors `System.Text.Json.dll` 11.0.0 `JsonSerializerOptions.GetTypeInfo<T>()` / `TryGetTypeInfo<T>(out JsonTypeInfo<T>?)` and `System.Text.Json.SourceGeneration.dll` 11.0.0 `[UnsafeAccessor]` member/constructor emission, `in`/`ref`/`ref readonly`/`out` constructor parameter semantics, and `init`-only seed preservation.
  - **Strongly typed metadata queries (`XmlSerializerOptions.GetTypeInfo<T>()` & `TryGetTypeInfo<T>(out XmlTypeInfo<T>?)`):** Freeze options on first use and share the exact single-resolution cache with `GetTypeInfo(Type)`, `TryGetTypeInfo(Type, out XmlTypeInfo?)`, and `XmlSerializer` operations. Generated contexts and typed resolvers return their exact `XmlTypeInfo<T>` reference directly (zero wrapping, AOT-safe); untyped resolvers (including `ReflectionXmlTypeInfoResolver`) return a cached `XmlTypeInfo<T>` projection while preserving exact `XmlTypeInfo` identity on `GetTypeInfo(Type)`. Resolver misses return `false` from `TryGetTypeInfo<T>` and throw the cached `NotSupportedException` from `GetTypeInfo<T>()`; resolver exceptions and wrong-type definitions always propagate.
  - **Explicitly included inaccessible members (`[XmlIncludeMember]`):** Dedicated opt-in counterpart to `[JsonInclude]` (since `[XmlInclude(Type)]` is reserved for polymorphism), usable alone (defaulting to CLR name) or combined with `[XmlElement]`, `[XmlAttribute]`, `[XmlText]`, `[XmlPropertyOrder]`, and `[XmlRequired]`. Supports `private`/`internal`/`protected`/`protected internal`/`private protected` properties, accessors (`private get`, `private`/`internal`/`protected` `set`/`init`), and fields (including nested/collection fields and serialize-only `readonly` fields) across both reflection and Roslyn source generation via `[UnsafeAccessor(UnsafeAccessorKind.Method/Field)]` (zero reflection, Full-Trim & NativeAOT safe). Unattributed inaccessible properties/setters/fields remain excluded.
  - **Attributed inaccessible constructors (`[XmlConstructor]`) & byref parameters (`in`/`ref`/`ref readonly`/`out`):** `[XmlConstructor]` now admits `private`, `internal`, `protected`, `protected internal`, and `private protected` parameterless and parameterized constructors across reflection and source generation (`[UnsafeAccessor(UnsafeAccessorKind.Constructor)]`). `in`, `ref`, and `ref readonly` constructor parameters bind by element type (respecting defaults and `RespectRequiredConstructorParameters`); `out` parameters receive an initialized output location and do not bind XML constructor arguments (matching writable properties populate normally after construction). Approved test migrations: `ConstructorMarkerTests.MarkedPrivate`, `AutomaticConstructorTests.AutoRef`, `AutomaticConstructorGenerationTests` (`in`/`ref`/`out` parameters and private `[XmlConstructor]` / `[XmlConstructor, SetsRequiredMembers]` cases), and `ZeroPrefixInitGenerationTests` (private `[XmlConstructor]` case) updated from `.NET 10` rejection to `.NET 11` selection; `MetadataQueryTests`/`MetadataTryQueryTests` disambiguate non-generic `GetMethod` lookups.
  - **Deliberate compatibility choice — absent `init`-only seed preservation (`PreserveInitOnlyPropertyDefaults`):** Existing `CoreXml` constructor-bound `init`-only contracts overwrite omitted `init`-only field/property initializers with typed defaults (`ZeroPrefixInitTests`, `InitOnlyConstructorTests`). To avoid silently altering existing XML wire behavior, `XmlSerializerOptions.PreserveInitOnlyPropertyDefaults` and `[XmlSourceGenerationOptions(PreserveInitOnlyPropertyDefaults = true)]` default to **`false`**. Opting into `true` adopts `.NET 11` STJ semantics: omitted `init`-only properties retain their constructor/initializer seed without invoking the setter, and present `init`-only properties invoke `set_Prop` via `MethodInvoker` (reflection) or `[UnsafeAccessor(UnsafeAccessorKind.Method)]` (source generation, Trim/NativeAOT-safe), including nested objects, collections, `[XmlIncludeMember] private init`, and C# `required` `init`-only properties.
  - **Documented exclusions & PE boundaries:**
    - Roslyn's default `MetadataImportOptions.Public` exposes `protected`/`protected internal` (and `[InternalsVisibleTo]` `internal`) PE members across assembly boundaries; cross-assembly `private` PE members require `MetadataImportOptions.All` because reference assemblies omit private metadata.
    - Models using `[XmlIncludeMember]`, inaccessible `[XmlConstructor]`, byref constructor parameters, or `PreserveInitOnlyPropertyDefaults = true` with `init`-only/required members bypass `FastRead`/`FastWrite`/`DirectHandler` and execute through the AOT-safe generated metadata + `[UnsafeAccessor]` path.
    - Runtime-only `XmlSerializerOptions.PreserveInitOnlyPropertyDefaults = true` does not invent ungenerated `[UnsafeAccessor]` setters on a source-generated `XmlSerializerContext` compiled with `PreserveInitOnlyPropertyDefaults = false`.
    - Unattributed inaccessible constructors, byref-returning (`ref`/`ref readonly`) properties, static/const/volatile/required `[XmlIncludeMember]` fields, and nested constructor-bound scalar objects remain excluded.

- **Expanded XML Naming, Type-Level Ignore, Open Generic Converters, `.NET 11` Numerics, `IReadOnlySet<T>`, and Extension Data:**
  - **Pinned upstream contract (`.NET 11.0.0` GA):** Mirrors `System.Text.Json.dll` 11.0.0 `JsonNamingPolicy.PascalCase`, `JsonKnownNamingPolicy.PascalCase`, `[JsonNamingPolicy]`, type-level `[JsonIgnore]`, open generic `[JsonConverter(typeof(MyConverter<>))]`, `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128` codecs & dictionary keys, `IReadOnlySet<T>`, and `IReadOnlyDictionary<,>` / DOM extension data.
  - **Naming policies & explicit expanded-name precedence:** Added `XmlNamingPolicy.PascalCase`, `XmlKnownNamingPolicy.PascalCase = 6`, `XmlSerializerOptions.PropertyNamingPolicy`, `[XmlSourceGenerationOptions(PropertyNamingPolicy = ...)]`, and `[XmlNamingPolicyAttribute]` (class/struct/interface/property/field, plus `protected` constructor for custom reflection subclasses). Precedence (highest to lowest): explicit `[XmlElement]`/`[XmlAttribute]` expanded name (local name + namespace) > member `[XmlNamingPolicy]` > type `[XmlNamingPolicy]` > `PropertyNamingPolicy` > CLR member name. Approved test migrations: `CamelCaseNamingPolicyTests`, `KnownNamingPolicyGenerationTests` (enum values `0..6` including `PascalCase`), and `DefaultOptionsTests` (`PropertyNamingPolicy`).
  - **Type-level ignore conditions & member overrides:** Expanded `[XmlIgnoreAttribute]` to `Class | Struct | Property | Field | Interface`. Type-level `XmlIgnoreCondition.Always` (the default) is rejected (`InvalidOperationException` in reflection; `CXMLG002` in source generation while preserving healthy sibling contexts). Member-level `[XmlIgnore(Condition = ...)]` (including `Never` and `Always`) overrides type-level ignore, which overrides `DefaultIgnoreCondition`. Non-nullable value types and `[XmlText]` degrade type-level `WhenWritingNull` cleanly to `Never`.
  - **Open generic converter attributes (`[XmlConverterAttribute]`):** Supports closed `XmlConverter<T>`, `XmlConverterFactory`, custom `CreateConverter` subclasses (reflection), and `.NET 11` open generic converters (`[XmlConverter(typeof(OptionConverter<>))]`, multi-arity `PairConverter<,>`) across reflection and Roslyn source generation (emitted directly as zero-reflection AOT-safe `new MyConverter<T>()`). Precedence: member `[XmlConverter]` (`XmlPropertyInfo.Converter`) > `XmlSerializerOptions.Converters` > type `[XmlConverter]` (`XmlTypeInfo.Converter`) > built-in.
  - **`.NET 11` extended numeric codecs & dictionary keys (`BFloat16`, `Decimal32`, `Decimal64`, `Decimal128`):** Implemented via zero-`#if` platform shim `src/CoreXml/Internal/Platform/NumericCompat.{cs,net10.cs,net11.cs}` (constant-folding to `false` on `net10.0`). Uses W3C XML Schema IEEE 754-2019 lexical/special-value rules (`INF`, `-INF`, `NaN`, `-0`, invariant culture round-trip) for scalars and dictionary keys (`Dictionary<K, V>`, `IReadOnlyDictionary<K, V>`, `ImmutableDictionary<K, V>`, `ImmutableSortedDictionary<K, V>`, `IImmutableDictionary<K, V>`) across reflection, source generation, and async `PipeReader`/`PipeWriter`. `DictionaryKeyPolicy` applies strictly to `string` keys and does not transform numeric keys. Existing integer dictionary key exclusions (`Dictionary<int, int>`) remain preserved.
  - **Separate numeric assessment — generic `Complex<T>` excluded (non-generic `System.Numerics.Complex` supported in `0.3.0`):** Non-generic `System.Numerics.Complex` is supported across reflection, source generation, and direct UTF-8 fast paths using a bounded culture-invariant `"{real},{imaginary}"` XSD double lexical form (`#1357`). `.NET 11` generic `Complex<T>` remains intentionally excluded from automatic scalar parity (use a custom `XmlConverter<Complex<T>>` or DTO wrapper).
  - **`IReadOnlySet<T>` & `[XmlExtensionData]`:** `IReadOnlySet<T>` serializes as a collection and deserializes into `HashSet<T>` across reflection, source generation (with `HashSet<T>` AOT rooting), and async streaming. `[XmlExtensionData]` supports `IDictionary<string, object?>`/`string?`/`XElement`, `IReadOnlyDictionary<string, object?>`/`string?`/`XElement`, `IDictionary<XName, XElement>`/`IReadOnlyDictionary<XName, XElement>`, `XElement` DOM container (capturing unknown attributes, unknown child elements, namespaces, and duplicate sibling elements), and `IList<XElement>`/`List<XElement>`/`IReadOnlyList<XElement>`. Pre-populated `IReadOnlyDictionary`/`IReadOnlyList` properties copy existing entries before merging incoming XML. Collisions against declared mapped attributes/elements on write and combinations with `XmlUnmappedMemberHandling.Disallow` throw `InvalidOperationException` (or `CXMLG002` at compile time).
  - **Documented exclusions:**
    - Runtime-only `XmlSerializerOptions.PropertyNamingPolicy` does not rewrite compile-time baked names on a source-generated `XmlSerializerContext` (use `[XmlSourceGenerationOptions(PropertyNamingPolicy = ...)]` or `[XmlNamingPolicy]`).
    - Custom `XmlNamingPolicyAttribute` and `XmlConverterAttribute` subclasses that rely on runtime code execution are reflection-only (compile-time source generation reports `CXMLG002`).
    - Generic `Complex<T>` is explicitly excluded from automatic scalar serialization.
    - Non-`string`, non-extended-numeric dictionary keys (such as `int`) remain excluded per existing XML dictionary contracts.

- **Async Sequence Serialization & Reusable XML Writer Options:**
  - **Pinned upstream contract (`.NET 11.0.0` GA):** Mirrors `System.Text.Json.dll` 11.0.0 `JsonSerializer.SerializeAsyncEnumerable<T>` (`Stream` and `PipeWriter` targets, plus nested `IAsyncEnumerable<T>` streaming serialization) and `Utf8JsonWriter.Reset(...)` with `JsonWriterOptions`.
  - **Explicit XML sequence framing (`XmlAsyncSequenceMode`):** Adapts async sequence output to XML 1.0 without applying newline-delimited JSON rules or pretending multiple roots are a single XML document:
    - `XmlAsyncSequenceMode.WrappedDocument` (default): emits a single well-formed UTF-8 XML 1.0 document (`<List><Item>...</Item></List>`, matching `List<T>` and `DeserializeAsyncEnumerable<T>` round-trip parity; empty sequences emit `<List />`).
    - `XmlAsyncSequenceMode.FramedDocuments` (opt-in): emits zero or more independent, self-contained well-formed UTF-8 XML 1.0 documents, each prefixed by the ASCII Record Separator byte (`0x1E`, RFC 7464-style framing). Because `0x1E` is strictly forbidden inside XML 1.0 documents, framing never collides with XML text, indentation, attributes, or CDATA, requires zero per-item pre-buffering, and emits 0 bytes for an empty sequence.
  - **Streaming backpressure, disposal & cancellation:** `XmlSerializer.SerializeAsyncEnumerable<T>` (6 overloads across `Stream`/`PipeWriter` and `XmlSerializerOptions`/`XmlSerializerContext`/`XmlTypeInfo<T>`) and nested wrapped/unwrapped `IAsyncEnumerable<T>` properties in `SerializeAsync` flush after each yielded item (and at `DefaultBufferSize` thresholds within large items), pause producers on `PipeWriter` backpressure, stop immediately on `FlushResult.IsCompleted`, always dispose `IAsyncEnumerator<T>` via `DisposeAsync()` on completion/cancellation/fault, and leave borrowed `Stream`/`PipeWriter` destinations open. Source generation emits AOT-safe `XmlPropertyInfo.WithAsyncEnumerable<TItem>()` adapters with zero reflection.
  - **Reusable XML writer options & lifecycle (`XmlWriterOptions`, `Utf8XmlWriter.Reset`, `Utf8XmlStreamWriter.Reset`):** Added `XmlWriterOptions` (`XmlEdition`, `MaxDepth`, `MaxNameLength`, `MaxAttributes`, `MaxDocumentBytes`, `NamespaceMode`, `LexicalMode`), options constructors, `Reset()` / `Reset(destination)` / `Reset(destination, XmlWriterOptions)`, and `IDisposable` (`Utf8XmlWriter`) / `IDisposable, IAsyncDisposable` (`Utf8XmlStreamWriter`). Both writers **borrow** their underlying sink/stream (never flushing, closing, or disposing it on `Reset` or `Dispose`), atomically validate arguments before mutating state, reset all element/attribute/namespace/name-cache/raw-validator/faulted/completed state (preventing edition or namespace leakage across documents), reject sink-callback reentry or overlapping async operations during `Reset`/`Dispose`, and throw `ObjectDisposedException` after disposal.
  - **Documented exclusions:**
    - Unframed concatenated multi-root XML streams and newline-delimited XML framing are intentionally excluded.
    - Synchronous `XmlSerializer.Serialize` rejects `IAsyncEnumerable<T>` with `NotSupportedException` (use `SerializeAsync` or `SerializeAsyncEnumerable`).
    - Deserializing nested `IAsyncEnumerable<T>` properties is excluded (`NotSupportedException`; use `DeserializeAsyncEnumerable<T>` for root scalar streams or deserialize into a concrete collection such as `List<T>`).

## Reader conversions and platform audit

The reader conversion audit targets SDK 11.0.100 and the .NET 11.0.0 runtime source at `deae2e32bf0e018e09d64597b7c59b62b73bb3ce`.

### XML contract

For generic `CoreXmlReader.ReadContentAs` and `ReadElementContentAs`, `byte[]` is one Base64 value. Spaces, tabs, CR and LF can occur within it. For `byte[][]` those four characters delimit independent Base64 items. Empty ranges contribute no item. Nonbreaking space stays in the token and fails conversion. The reader still owns XML parsing, normalization, the failure location and cursor state.

The net11 asset counts nonempty list ranges before decoding directly into the final array slots. This removes the split strings and token array. Both targets pass the original scalar string to `Convert.FromBase64String`, which already accepts XML whitespace. This avoids allocating a trimmed copy. A trial using a trimmed span for a whitespace-padded 64 KiB scalar reduced allocations but regressed elapsed time on the public reader benchmark. The BCL decoder can still use temporary storage and allocates decoded bytes. The net10 asset retains its Convert path. Nonzero unused pad bits follow the deployed runtime's Convert behavior, accepted on .NET 10 and rejected on .NET 11. Existing DTO conversion and generator contracts are independent of this reader conversion. [Convert delegation](https://github.com/dotnet/runtime/blob/deae2e32bf0e018e09d64597b7c59b62b73bb3ce/src/libraries/System.Private.CoreLib/src/System/Convert.cs#L2512-L2522) · [Base64.DecodeFromChars](https://github.com/dotnet/runtime/blob/deae2e32bf0e018e09d64597b7c59b62b73bb3ce/src/libraries/System.Private.CoreLib/src/System/Buffers/Text/Base64Decoder.cs#L234-L253)

### Other candidates

| Candidate | Decision |
| --- | --- |
| C# 15 collection arguments, extension indexers, labeled exits and nonvirtual static interface members | The list needs a fixed-length array. Counting ranges makes its size exact. No comparer, indexer surface, nested exit or interface dispatch is needed here. Existing ordinal comparers stay explicit. |
| Unions, closed hierarchies and memory safety | Opt-in polymorphism covers C# 15 unions and closed hierarchies. Keep generated consumer syntax compatible with C# 14 and the analyzer host on net10. Preview memory-safety annotations require separate opt-in. |
| Rune casing, UTF-16 validation and UTF-8 invalid-subsequence search | XML names use ordinal identity. Unicode validity alone permits XML-forbidden controls and U+FFFE/U+FFFF. Keep XML checks and existing cursor diagnostics. The validated UTF-8 path needs a boolean and the segmented reader also distinguishes incomplete scalars. |
| Partial numeric parsing and SIMD | Numeric elements require a whole token and XML-specific signs, exponent and infinity rules. Retain full consumption checks. Use BCL span search and decoding for portable vectorization without a hardware-specific dispatch path. |
| Numeric types, compression and HTTP | Extended numerics handle the new `.NET 11` floating types and negative zero; memory-backed streams and `SerializeAsyncEnumerable` cover stream selection and sequence framing. Zstandard framing and HTTP negotiation belong to `CoreXml.Compression` and `CoreXml.Http`. HTTP charset staging has its own explicit transport contract. |
| JIT, AOT, CPU and compatibility | Runtime code generation and instruction selection follow the target runtime. Preserve portable managed code and the SDK's supported CPU baseline. The reader change adds no dynamic code or reflection roots. Package execution and native publish checks are distinct evidence. Retain the runtime Base64 profile above and existing ConcurrentDictionary assembly handling. |

[.NET 11 library changes](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/libraries) · [C# 15](https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-15) · [runtime and hardware](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/runtime) · [breaking changes](https://learn.microsoft.com/dotnet/core/compatibility/11)

## Servicing and contract review

The `.NET 10` servicing host profile was upgraded from SDK `10.0.300` / runtime `10.0.8` to SDK `10.0.405` / runtime [10.0.16](https://github.com/dotnet/core/blob/main/release-notes/10.0/10.0.16/10.0.16.md) (Roslyn `5.9.0-1.26570.119`, `Microsoft.NETCore.App.Ref` `10.0.16`, 167 DLLs, byte-identical between the SDK tarball and NuGet cache, remediating `GHSA-p3jp-9v83-76w9`). The `.NET 11` / `C# 15` platform review uses SDK 11.0.101 and runtime [11.0.1](https://github.com/dotnet/core/blob/main/release-notes/11.0/11.0.1/11.0.1.md) with `Microsoft.NETCore.App.Ref` 11.0.1. The corresponding runtime source is [ee35810](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Text.Json). The SDK and shared runtime report the unified build commit [d203efb](https://github.com/dotnet/dotnet/tree/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/libraries/System.Text.Json). The generator parser at both revisions has the same SHA-256, `20cac5bb1545bd082681c3e6715da8697c7f30cf6a5951beafba1178744016d2`. Earlier measurements retain their original runtime versions.

### XML decisions

| Area | Mapping and compatibility boundary | Regression witnesses |
| --- | --- | --- |
| A · runtime async | Enable on the net11 asset. Keep net10 compatible with the older compiler host. Verify method metadata, suspension, cancellation and ownership separately from throughput. | `RuntimeAsyncVerificationTests` and the external package consumer |
| B · [memory streams](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/libraries#in-memory-stream-adapters) | Direct dispatch is limited to known stream implementations. Honor stream overrides, segment offsets, pipe backpressure and split UTF-8 scalars. | `MemoryBackedStreamsTests`, `ByteMemoryScalarTests` and `SourceGenPipeStreamingTests` |
| C · unions | Preserve XML tags, expanded names and explicit case classifiers. F# uses its own reflection plan and field names or XML annotations. The [JSON F# converter](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Text.Json/src/System/Text/Json/Serialization/Converters/FSharp/FSharpUnionConverter.cs) also applies property naming policy and constructor presence checks. Applying these automatically to XML cases would change existing names and missing-field handling. | `UnionContractsTests` and `FSharpUnionTests.fs` |
| D · polymorphism | Closed hierarchies use opt-in discovery with explicit registrations taking priority. Open generic registrations need a closed, assignable derived type. Keep XML discriminators, namespace checks and allowlists. | `PolymorphismClosedHierarchyTests` |
| E · source generation | Typed metadata, opted-in nonpublic access and byref constructors operate within the access boundaries above. Preserve the legacy omitted-init behavior by default. With `PreserveInitOnlyPropertyDefaults`, missing seeds survive and mapped C# required properties enforce presence. The [JSON resolver](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Text.Json/src/System/Text/Json/Serialization/Metadata/DefaultJsonTypeInfoResolver.Helpers.cs#L544-L546) exempts constructors marked `SetsRequiredMembers`. XML keeps its existing opt-in rule and explicit `XmlRequired`. | `RequiredConstructorTests`, `P7EGeneratedContractsTests` |
| F · naming, conversion and collections | Match [total generic arity](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Text.Json/gen/JsonSourceGenerator.Parser.cs#L3084-L3130) from outer to inner types. A nongeneric converter can inherit all type arguments from its parent. Keep constraints on the constructed owner. Preserve XML name precedence, qualified overflow content, read-only sets and net11 numeric grammar. | `P7FContractsTests`, including the net11 partial |
| G · sequences and writer reuse | Newlines can occur in XML data. Use the wrapped document or record-separated framing above. Writer reset must isolate namespaces, quotas and outstanding async operations. | `P7GAsyncSequenceAndWriterResetTests` |
| H · text and parsing | Retain the [reader conversion decisions](#reader-conversions-and-platform-audit). A prefix parse cannot establish that the rest of a scalar is valid XML content. | Reader conversion tests and benchmark correctness checks |

### Scope of the upstream review

The [library inventory](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/libraries), [runtime notes](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/runtime), [SDK changes](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-11/sdk), [C# 15 changes](https://learn.microsoft.com/dotnet/csharp/whats-new/csharp-15) and [compatibility index](https://learn.microsoft.com/dotnet/core/compatibility/11) inform the following decisions.

- Retain whole-token XML conversion, ordinal name comparisons and existing code-point checks. Decimal formatting, negative zero, invalid surrogates and Base64 padding need explicit wire tests. StringBuilder chunk movement, random values, LINQ joins and bit-array operations have no role in these conversions.
- Retain `Nullable.GetUnderlyingType` for existing runtime types. Constructor argument binding uses parameter types. Generic constructor enumeration, metadata-only loading, assembly location hooks, OS pipe handles and file locking do not address these contracts. Runtime pipeline scheduling, JIT and AOT improvements apply through the deployed runtime. No new ISA requirement is introduced in the serializer.
- Compression and HTTP request coding require explicit negotiation and bounded decompression in `CoreXml.Compression`. Archive formats, CBOR and regex changes do not define an XML representation. Transport, cryptography and trust policy remain endpoint concerns. Process execution, console, diagnostics, caching, logging, configuration, validation, client UI and application framework changes add no serializer surface.
- Keep the generator on its net10 compiler host. Check package binding and warnings on the actual SDKs before adopting a compiler feature. Preserve the [suffix routing](../Directory.Build.targets) and separate public API baselines. A routing probe using real MSBuild targets selected the matching files on net10 and net11, and the net11 implementation for a simulated net12 target. Late mixed-case mismatches failed in all three cases. The simulation exercises project evaluation only.

### Evidence boundaries

The [external consumer instructions](../tests/CoreXml.PublishSmoke/README.md#local-package-consumers-on-both-sdks) check same-configuration local packages under each compiler host. The Rust consumer also checks cross-configuration net10 builds and negative diagnostics. Publish and execute `AotGate.csproj` separately for self-contained trimmed JIT and NativeAOT with each runtime. It covers selected generated contracts and integrations. F# reflection, arbitrary contracts and live CoreWCF transports are outside that deployment claim. A release or public package publication requires a separate decision.

## Fuzzing and Security Audit Runbook

`tools/CoreXml.Fuzzing` provides an **11-target harness** (`reader`, `pipe`, `c14n`, `xsw`, `zstd`, `soap`, `json`, `serializer`, `schema`, `container`, `encoding`) backed by **8 deterministic seed corpora**, SharpFuzz + `libfuzzer-dotnet`, and a zero-dependency in-process mutation driver, paired with permanent CI regressions in `tests/CoreXml.FuzzRegressions` (including `V020SecurityAndFuzzRegressionTests` and `ZstdDeterministicMutationSweep_ZeroFindings`).

- **Input framing (4-byte header):** `input[0]` flags (`bit0` `AllowDtd`, `bit1` `SingleByteChunking`, `bit2` `UseXml11`/`JsonToXml`/`ZstdLowWindow`, `bit3` `UseXml10Fourth`, `bit4` `UsePrefixList`, `bit5` `UseFramedSequence`), `input[1]` chunk hint (`>= 1`), `input[2]` mutation selector, `input[3]` secondary selector, `input[4..]` payload.

```sh
# Zero-dependency in-process smoke across all 11 targets
tools/CoreXml.Fuzzing/run-fuzz.sh smoke
tools/CoreXml.Fuzzing/run-fuzz.sh inproc reader 15

# Coverage-guided SharpFuzz + libfuzzer-dotnet (Linux; net11.0 includes zstd)
tools/CoreXml.Fuzzing/run-fuzz.sh sharpfuzz reader 60

# Deterministic crash replay and permanent regression suite
tools/CoreXml.Fuzzing/run-fuzz.sh replay reader ./artifacts/fuzz-crashes/crash-xxxx
dotnet test tests/CoreXml.FuzzRegressions/CoreXml.FuzzRegressions.csproj -c Release
```

## Signed Checkpoints and Release Provenance

[`tools/stx-workflow/provenance.py`](../tools/stx-workflow/provenance.py) verifies **local SSH-signed, annotated Git tags** and reproducible checksum manifests (`SHA256SUMS.txt` + `source.tar`). Establish trust out of band with an OpenSSH `allowed_signers` file and expected principal:

```sh
tool=tools/stx-workflow/provenance.py
trust=(--allowed-signers "$SIGNERS" --principal "$PRINCIPAL")
git -c gpg.ssh.allowedSignersFile="$SIGNERS" verify-tag "refs/tags/$TAG"
python3 -I -B "$tool" create checkpoint "$TAG" checkpoint "${trust[@]}"
python3 -I -B "$tool" verify checkpoint "$TAG" checkpoint "${trust[@]}"
python3 -I -B "$tool" create release "$TAG" release-bundle "${trust[@]}" --packages packages
python3 -I -B "$tool" verify release "$TAG" release-bundle "${trust[@]}" --manifest-sha256 "$TRUSTED_SHA256"
```

- **Package scope:** [`.github/workflows/release.yml`](../.github/workflows/release.yml) packs and checks all **51** packable packages (**49** runtime `.nupkg` + `.snupkg` pairs, plus **2** analyzer-only `.nupkg` packages: `CoreXml.SourceGeneration` and `CoreXml.Analyzers`). [`tests/CoreXml.PublishSmoke/verify_packages.py`](../tests/CoreXml.PublishSmoke/verify_packages.py) verifies external consumption on `net10.0` (50 packages) and `net11.0` (51 packages).
- **Build provenance attestations:** [`.github/workflows/release.yml`](../.github/workflows/release.yml) runs `actions/attest-build-provenance` (SHA-pinned) with job-scoped `id-token: write` and `attestations: write` across all `.nupkg` and `.snupkg` artifacts. Verify each package with `gh attestation verify "$file" --repo ChaseDRedmon/CoreXml --source-digest "$commit" --signer-workflow ChaseDRedmon/CoreXml/.github/workflows/release.yml`. OpenTimestamps (`.ots`) proofs remain external and optional. Run local CLI unit tests with `python3 -I -B -m unittest discover -s tools/stx-workflow -p 'test_*.py' -v`.

## Supply-Chain Hardening

- **GitHub Actions & runners:** All `uses:` references across [`ci.yml`](../.github/workflows/ci.yml), [`release.yml`](../.github/workflows/release.yml), and [`dependency-submission.yml`](../.github/workflows/dependency-submission.yml) are SHA-pinned first-party `actions/*` and official `NuGet/login` commits on pinned runner images (`ubuntu-24.04`, `windows-2025`, `macos-15`). Top-level permissions default to `contents: read` (empty `{}` on `dependency-submission.yml`), checkouts disable `persist-credentials`, `ci.yml` scopes concurrency per ref without cancelling `main`, and `release.yml` sets `timeout-minutes: 45`.
- **NuGet source mapping, CPM & auditing:** Root [`nuget.config`](../nuget.config) clears inherited sources and maps `*` exclusively to `https://api.nuget.org/v3/index.json`. [`Directory.Packages.props`](../Directory.Packages.props) enables Central Package Management (`ManagePackageVersionsCentrally=true`) with `CentralPackageTransitivePinningEnabled=true` for centralized transitive CVE overrides. [`Directory.Build.props`](../Directory.Build.props) explicitly sets `NuGetAudit=true`, `NuGetAuditMode=all`, and `NuGetAuditLevel=low`.
- **Committed lock files:** All projects in `CoreXml.slnx`, `CoreXml.CoreWCF.slnx`, and `tests/CoreXml.BclParity.Tests` commit `packages.lock.json` (`RestorePackagesWithLockFile=true`), and CI enforces `RestoreLockedMode=true` via `ContinuousIntegrationBuild=true`. Rust builds enforce `Cargo.lock` with `--locked`. Offline local-feed `*Deployment.csproj` fixtures and standalone non-solution projects opt out explicitly.
- **Dependabot & CPM transitive visibility:** [`.github/dependabot.yml`](../.github/dependabot.yml) enforces a 7-day `cooldown` across `github-actions`, `nuget`, and both `cargo` directories (`/tools/stx-workflow` and `/benchmarks/CoreXml.PubMedBenchmarks/rust`). Because GitHub's static Dependency Graph parser does not evaluate `Directory.Packages.props` or parse NuGet `packages.lock.json` natively, [`.github/workflows/dependency-submission.yml`](../.github/workflows/dependency-submission.yml) runs [`tools/stx-workflow/submit_nuget_dependencies.py`](../tools/stx-workflow/submit_nuget_dependencies.py) on pushes to `main` (and manual `workflow_dispatch`) to submit the exact direct and transitive dependency tree from committed `packages.lock.json` files to the Dependency Submission API (job-scoped `contents: write`, never triggered on PRs).

## Core Reader, Writer, and Serializer Architecture

`CoreXml` separates low-level tokenizers, serializer fast paths, general `CoreXmlReader`/`CoreXmlWriter` bridges, and the full W3C conformance fallback into explicit tiers:

### Read & Deserialization Ladder (Fastest to Most General)

1. **Upfront O(1) header classification (`XmlInputRouteClassifier`):** Inspects only the optional UTF-8 BOM, optional leading `<?xml ...?>` declaration (bounded to 256 bytes), leading whitespace, and first two opening bytes to route directly to `FastUtf8Eligible` (Tier 1), `GeneralUtf8Only` (skip Tier 1, check Tier 2), or `ConformanceFallback` (skip both Tier 1 and Tier 2, jump straight to Tier 3). For `string` / `ReadOnlySpan<char>` inputs, `IsFastCharHeaderEligible` avoids UTF-16→UTF-8 buffer rental and transcoding when the header requires Tier 3.
2. **Boundary transcoding (non-UTF-8 inputs entering UTF-8 routes):** `XmlEncoding.TranscodeUtf16ToUtf8(...)` (span) and `XmlTranscodingReadStream` (streaming UTF-16/UTF-32/Latin-1/Windows-1252/ASCII → UTF-8).
3. **Tier 1 — Direct UTF-8 span fast path (`FastXmlReader`):** `[EditorBrowsable(Never)]` stack-only `ref struct` over a contiguous `ReadOnlySpan<byte>` providing fused element/scalar/polymorphic reads (including optional single UTF-8 BOM, strictly-validated UTF-8 XML 1.0 `<?xml version="1.0" ...?>` declarations, and leading whitespace) for `CoreXml.SourceGeneration` (`TryDeserialize`), compiled `ReflectionFastRead`, and NativeAOT-safe interpreted `ReflectionFastRead`. Bails out cleanly to Tier 2/3 for custom converters, DTDs, XML 1.1, `xml:space`, or unsupported shapes.
4. **Tier 1b — True async streaming UTF-8 path (`Utf8XmlReader`):** Public `ref struct` tokenizer over `ReadOnlySequence<byte>` / `PipeReader` (supporting partial-chunk resumption via `Utf8XmlReaderState` and `XmlVersion.Xml11`, with DTDs always prohibited). Backs `XmlSerializer.AsyncStreamRead.Engine` (`StreamingReadPlan`) and `XmlDocument.Parse`.
5. **Tier 2 — General UTF-8 `CoreXmlReader` (`Utf8CoreXmlReader`):** Internal `CoreXmlReader` class reading directly from UTF-8 `byte[]` with no `TextReader` decode. Serves `XmlSerializer.ReadRoot`, custom `XmlConverter<T>` / `IXmlSerializable`, source-generated `CoreReader` paths, and `XmlDocumentNode`/`XmlElementNode` byte parsing. Throws `Utf8CoreXmlReaderFallbackException` to retry on Tier 3 if it hits DTDs, XML 1.1, `xml:space`, or non-UTF-8 encoding.
6. **Tier 3 — Full W3C conformance `CoreXmlReader` (`Utf16ConformanceXmlReader`):** Internal UTF-16 `char[]` parser (`Utf16ParserInput` + `XmlStreamTextReader` + `src/CoreXml/Dtd/*`, wrapped by `DepthLimitedXmlReader`). Handles opt-in DTDs & entity expansion, XML 1.1, `xml:space`, mid-prolog `<?xml encoding="..."?>` switching, `TextReader` inputs, and full W3C error diagnostics.

### Write & Serialization Ladder (100% UTF-8 Native Internally)

1. **Tier 1 — Direct UTF-8 buffer fast path (`FastUtf8Buffer`):** `[EditorBrowsable(Never)]` `ref struct` writing pre-encoded UTF-8 literals and scalars into `IBufferWriter<byte>` / pooled buffers for `CoreXml.SourceGeneration` (`TrySerialize`) and `ReflectionFastWrite` (compiled & interpreted).
2. **Tier 2 — General UTF-8 `CoreXmlWriter` (`CoreUtf8XmlWriter` / `Utf8XmlWriter`):** Handles namespaces, indentation, custom `XmlConverter<T>` / `IXmlSerializable`, `CoreXmlWriter` callers, and mutable DOM (`XmlDocumentNode`/`XmlElementNode`) output.
3. **Boundary output transcoding (opt-in only):** `string` / `TextWriter` callers decode at the edge; non-UTF-8 byte streams use `XmlTranscodingWriteStream`.
