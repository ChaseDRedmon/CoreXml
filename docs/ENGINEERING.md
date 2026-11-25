# Local engineering workflow

Setup verified 2026-11-25 against main `a8c860d33e9067a000b881db603e46f41e33244f`. This is a tooling/compatibility record, not a second backlog or a product acceptance result. [PLAN](PLAN.md) defines the milestone dependencies; GitHub owns task status; [VERIFICATION](VERIFICATION.md) defines the test and evidence gates. [Project instructions](../AGENTS.md) apply to isolated worktrees as well as the original checkout.

## Supported harness

Use the existing Pi installation, not a second orchestrator. The locally installed baseline was retained without upgrades, credential changes, new hooks or new packages:

| Component | Observed installed version / check |
|---|---|
| [Pi](https://github.com/earendil-works/pi/releases/tag/v1.6.0) | 1.6.0; Node 26.13.1; `pi --version`, `pi list`, `pi --offline --list-models gpt-6` succeeded. The existing goal-loop and subagent tools were callable in the live session. |
| Local extensions and skills | Existing `goal-loop.ts`, `subagent/`, Fast mode/status, coding MCP, token-rate and Ponytail review extension; autonomous-delivery skill and the existing Ponytail package (`git:github.com/DietrichGebert/ponytail@v4.10.0`). Active skill discovery and bounded role dispatch observed. |
| Models | Catalog included `openai-codex/gpt-6-luna`, `gpt-6.1-sol`, `gpt-6.2-sol` and other Codex/Hugging Face entries. Availability is not evidence of quality, cost or successful execution of every model. Keep the established explicit `stx-pilot-researcher` (Codex Luna/low), `stx-pilot-sol-worker` and `stx-pilot-reviewer` (Codex 6.1 Sol/medium) roles. Separate coordinator planning and fresh evaluators; the small researcher smoke read the pinned SDK and five M1 criteria from a new worktree. Previous exact-route delivery receipts remain the acceptance evidence, not merely the catalog. |
| MCP | Passenger and Microsoft Learn tools actually discoverable, plus an unrelated Home Assistant MCP server (not used for engineering). Passenger `workspace` returned the seven-project .NET solution, trusted original folder and ready language server. It correctly rejected the external feature worktree. |
| Navigation | `graphifyy` 0.9.63 installed as a uv tool; Graphify CLI code-only extraction and query passed. C# LS 0.23.0 and Roslyn language server 5.9.0-1.26303.1 installed as .NET tools; version commands passed. |
| Build | SDK 10.0.300 selected by `global.json`; Microsoft.NETCore.App and Microsoft.AspNetCore.App 10.0.8 installed. Other installed bands remain untouched. `dotnet --help` lists restore/build/test/pack/publish. |
| Git/verification/profiling | Git 2.56.1, GitHub CLI 2.104.0, Rust/Cargo 1.93.1, clang available, dotnet-dump 9.0.661903 and ilspycmd 9.1.0.7988 installed. Existing benchmark project and Rust `stx-workflow` available; the latter printed its usage (exit 1 for `--help`, not a gate result). `perf` not on PATH; no new profiler needed for this setup. |

Read-only GitHub access verified the repository main, its open issues/PRs and M1 milestone. No new GitHub task system or credentials needed. Existing Pi configuration is user-local; use the supported `pi list`, `pi --offline --list-models` and `/reload` or fresh invocation when configuration changes. Do not change the active session or trust unrelated project resources merely to test discovery. A fresh bounded subagent invocation from the setup worktree succeeded; no restart of the delivery session was needed.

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
- Use exact named roles through `subagent` (maximum three child processes per Pi process). Keep two nonoverlapping implementation owners when possible and a fresh independent reviewer. Do not automatically substitute a different model or tier if the requested model cannot resolve. Record actual receipts; self-reported model/effort may be unknown.
- Reconcile the active checkpoint, actual remote main and existing worktrees before effects. Use `/tmp/stx-active-checkpoint.json` on this host for the existing handoff; it points to exact local worktrees/evidence, not a competing backlog. Preserve completed and failed evidence. Commit before provenance-sensitive stamped package gates; a tested tree is not necessarily a merge-stamped package. Use normal expected-head merges only after independent exact-head acceptance.

### Read-only navigation

Graphify indexes only a designated source tree in a fresh output directory. The smoke used the clean M3 `src` tree: 13 code files, extractor output 449 nodes/1052 edges; the query loaded a graph with 463 nodes and found 40 nearby nodes for `ScalarConstructor`. The difference reflects what each command reported; this is not an authoritative semantic reference graph. No semantic LLM extraction or external labeling was used. Commands for a new run, with `WORKTREE` an existing intended checkout, `INDEX_DIR` a fresh absolute private evidence directory, and `GRAPHIFY` the absolute installed executable:

```sh
rtk proxy mkdir -m 700 "$INDEX_DIR"
rtk proxy env -i HOME="$INDEX_DIR" PATH=/usr/bin:/bin LANG=C.UTF-8 "$GRAPHIFY" extract "$WORKTREE/src" --code-only --no-cluster --out "$INDEX_DIR"
rtk proxy env -i HOME="$INDEX_DIR" PATH=/usr/bin:/bin LANG=C.UTF-8 "$GRAPHIFY" query 'ScalarConstructor' --graph "$INDEX_DIR/graphify-out/graph.json" --budget 1000
```

Prefer Passenger symbol/definition/usages and targeted diagnostics within an authorized open folder. Its external-worktree access rejection is a real limitation; do not request full access or trust a folder without authorization. Use the installed C# LS/Roslyn tools where an authorized workspace/client is available, or read-only targeted source tracing otherwise. The language server binaries' version checks do not establish a second connected LSP client. No editor change or trust override was made.

### Compiler-host and hosted support row (#128)

The generator and generator tests reference `Microsoft.CodeAnalysis.dll` and
`Microsoft.CodeAnalysis.CSharp.dll` from `$(MSBuildSDKsPath)/../Roslyn/bincore`,
not an independently selected NuGet compiler. SDK selection therefore matters:
`global.json` requests 10.0.300 with `latestPatch` roll-forward. Record the
actually selected patch, not just the requested version or latest installed SDK.

| Host row | Support / evidence boundary |
|---|---|
| Local Linux x64, SDK 10.0.300 / Roslyn 5.6, net10.0 | Existing bounded compiler-host acceptance recorded in [PLAN](PLAN.md#remaining-parity-and-release-obligations); not universal host compatibility. |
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
separate authorization and matching retained evidence under [VERIFICATION](VERIFICATION.md#shared-verification-matrix-issue-92).

### Build, package and measurement

Start from `System.Text.Xml.slnx`, [workflow CLI instructions](../tools/stx-workflow/README.md), [shared gate matrix](VERIFICATION.md) and [performance methodology](PERFORMANCE.md). Actual checks are selected per contract and performed only in the final gate. Preserve exact source/PE bindings, current matching local packages, independent expected warnings, literal output and real full-trim/NativeAOT execution if selected. Run regression before a separate solution build. Benchmark actual repeatable warm/cold equivalent-XML runs, not only capability/help probes. No builds, tests, package publication, deployment, benchmarks or new library gate were run for this tooling setup. Prior successful #102 delivery and finite deployment receipts remain separate historical product evidence.
