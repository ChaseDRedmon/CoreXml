# Reusable local workflows

> **Current status (`main`):** Built with Rust `1.93+` alongside `.NET` SDK `11.0.101` (`global.json`). Note two scope boundaries for the Rust subcommands below:
> - `verify-packages` covers the legacy 2-package (`System.Text.Xml` + `System.Text.Xml.SourceGeneration`) check; full **14-package** verification across `net10.0` and `net11.0` runs via `tests/System.Text.Xml.PublishSmoke/verify_packages.py`.
> - `tests/System.Text.Xml.WarningConsumers/` has since expanded to **126 serializer routes + 6 reflection acquisitions = 132 sites** (`expected.json` `current: 132`); the subsections below preserve the earlier epoch notes (`46+6=52` / `104` diagnostics).

## Additive async warning migration (#14 comment 7172807163)

At base `159286d1e69fe9d2344c5877024d1d21947118ed`, the live contract is **46 serializer routes + 6 reflection acquisitions = 52 sites**, requiring **52 IL2026 + 52 IL3050 errors (104 total)**. Positive and analysis-disabled roles still require zero diagnostics. The standalone recipe and shared CLI use the additively extended `expected.json` and unchanged exact jq checker; aggregate counts alone are not acceptance.

NegativeConsumer lines 1–58, all 48 old expected records, all 42 old route chains, reflection patterns, warning-free controls and baseline provenance are retained. Lines 59–62 append four literal signature/source-file/DocID records. The binding overlay parses all four partial source files together and selects direct serializer members. Async chains bind preparation, reader setup, scalar reads and write engines; enumeration also checks construction, GetAsyncEnumerator, MoveNextAsync, MoveCore and Content. Source mutations cover async preparation/setup, deferred movement/scalar calls and explicit metadata loss. Historical loop23 remains 41+6=47, and the corrected pre-async oracle remains 42+6=48; neither is relabeled.

The migration is source-only pending fresh independent review and coordinator-authorized combined V1/W1 regression and separate build. No new compiler, trim or AOT execution result is claimed. Older phase notes below describe their original 42/48 inputs, not the current recipe.


One Rust executable replaces maintained Python workflow tools. It contains no commit, push,
publication, issue mutation, deployment or release command. Historical per-epoch programs are
source evidence, not runnable presets: never replay them as part of this migration.

## Build once

Rust 1.93+ and Unix are required for process-group capture. Dependencies are pinned in
`Cargo.lock`. The .NET packages do not depend on this crate.

```sh
cargo test --locked --release --manifest-path tools/stx-workflow/Cargo.toml
tools/stx-workflow/target/release/stx-workflow verify-packages artifacts/package-check \
  --configuration Release --consumer-configuration Debug
```

Run from the repository; `global.json` selects the .NET SDK. The default repository path is
compiled from this crate's location. Use `--root PATH` before the subcommand for another checkout.
Package verification deliberately retains its external temporary consumer/cache directories.
It does not rebuild missing package DLLs or fall back to the opposite configuration.

## Local preview packages (#113)

`--package-version` is optional and may occur only once with a value. Omission retains
`0.0.0-local`, including the existing pack argv (`-p:PackageVersion=0.0.0-local`, no added
`-p:Version`), filenames, bare PackageReference literals, selected asset keys and result/case
manifest version. Explicit `0.0.0-local` is rejected: explicit values must match the entire
lexical grammar `major.minor.patch-preview.N`. Each core component is `0` or an ASCII digit
`1`–`9` followed by zero or more ASCII digits; N is a positive component with no leading zero.
No whitespace, signs, leading zeroes, paths, ranges, XML/MSBuild syntax, build metadata or
other suffixes are accepted. Validation is lexical, without a new versioning dependency or
integer-width limit; the SDK may impose its own numeric limits.

For an authorized preview gate, first restore and build **both production projects** from the
actual reviewed candidate with matching properties (Release shown; qualify Debug separately
when selected). `NUGET_CONFIG` must be the coordinator-approved absolute offline NuGet
configuration; use the private cache and cleared environment described below. These are
preparation commands, not commands run by `verify-packages`:

```sh
set -e
for name in System.Text.Xml System.Text.Xml.SourceGeneration; do
  rtk proxy dotnet restore "src/$name/$name.csproj" --configfile "$NUGET_CONFIG" -p:Configuration=Release \
    -p:NuGetAudit=false -p:DisableImplicitLibraryPacksFolder=true -p:DisableImplicitNuGetFallbackFolder=true \
    -p:Version=0.1.0-preview.1 -p:PackageVersion=0.1.0-preview.1
  rtk proxy dotnet build "src/$name/$name.csproj" -c Release --no-restore \
    -p:Version=0.1.0-preview.1 -p:PackageVersion=0.1.0-preview.1
done
rtk proxy tools/stx-workflow/target/release/stx-workflow \
  verify-packages artifacts/preview-package-check-new \
  --configuration Release --consumer-configuration Debug --package-version 0.1.0-preview.1
```

Use a fresh evidence directory and the coordinator-approved offline inputs, private caches and
capture policy. Both selected pack calls use `--no-build --no-restore` and exactly
`-p:Version=0.1.0-preview.1 -p:PackageVersion=0.1.0-preview.1`. Qualify the matching restored
inputs and actual selected assembly metadata separately: pack cannot repair an old compiled
DLL's version. Existing payload equality, pins and package checks do **not** prove that an old
compiled DLL was built with the requested version.

The private local feed must contain `System.Text.Xml.0.1.0-preview.1.nupkg` and
`System.Text.Xml.SourceGeneration.0.1.0-preview.1.nupkg`. The verifier checks each actual
nuspec for exactly one matching `id` and one matching `version`, including when the option is
omitted; filenames alone are insufficient. It retains README/description/repository/no-dependency,
layout, selected build DLL/PDB pins and packaged DLL byte checks. Consumer PackageReferences use the same selected
version, and `project.assets.json` library keys must be exactly `System.Text.Xml/0.1.0-preview.1`
and, only for analyzer consumers, `System.Text.Xml.SourceGeneration/0.1.0-preview.1`.
Stale `0.0.0-local` keys or extra libraries reject; restore sources must be the private feed only.
This is local unsigned preview verification, not public-feed publication or release approval.
Project distribution licensing, signing and publication authorization remain separate holds.
All existing negative, capture, ABI/identity, generated-source and corpus policies remain in force;
this option does not alter active #106 `0.0.0-local` gates or establish source-to-PE provenance.

## Cause-exclusive package negatives (#104)

`verify-packages` requires the repository SDK/build inputs and already-built selected net10.0
runtime/analyzer DLLs **and sibling PDBs**. It never rebuilds missing inputs or uses the other
package configuration. Run it with the coordinator's cleared allowlist and private HOME/CLIHOME/TMP;
package capture supplies environment overrides, not `env_clear` or a sandbox.

Each intended negative must exit **1** with complete, separately parsed UTF-8 LF streams. The
missing-analyzer fixture requires all seven exact CS0534 context causes; invalid-setting requires
both the MaxDepth STXG005 and BadContext CS0534 causes. Every error record must match the pinned
fixture's complete message, source, project, line and column. ID tokens, arbitrary nonzero exits,
missing/extra/codeless/unparsed errors and duplicate originals reject. One byte-identical MSBuild
failure-summary copy is allowed. This is a bounded SDK10.0.300/C.UTF-8 diagnostic grammar.

No `Consumer.dll` may occur under the selected **consumer** configuration's bin or obj tree,
including ref/refint/intermediates. A preexisting opposite-configuration DLL remains permitted.
Source, package and output bytes/modes/membership are retained before use and rechecked around
stages and terminal acceptance. Retained blobs, manifests, expectations and the command index
cannot be silently replaced or rebaselined; unexpected output members reject. Failed/partial
receipts remain, with no automatic retry or cleanup. These are trusted-filesystem consistency
checks, not authentication, source-to-PE proof, atomic/crash-safe storage or race-proof isolation.

The new 41-test source census is not execution evidence; matching Rust/native package and warning
receipts are required. Mock DLL/PDB bytes and fake `dotnet` transcripts are plumbing controls only.

## Linked reader/writer package source closure (#7/#9)

`verify-packages` also retains `src/System.Text.Xml/Internal/Reader` as `reader-source-pins.json`
in the existing trusted source fence, also within the runtime-source membership fence. The 13 owned reader/DTD implementation files are all required regular, non-symlink files: `StandardXmlReader.cs`,
`StandardXmlReader.Navigation.cs`, `ReaderNamespaceContext.cs`, `ParserContracts.cs`, `ParserInput.cs`, and
`XmlStreamTextReader.cs` under `src/System.Text.Xml/Internal/Reader`, plus `DtdModel.cs`, `InternalSubsetReader.cs`,
`InternalSubsetReader.Attributes.cs`, `InternalSubsetReader.Elements.cs`, `InternalSubsetReader.Entities.cs`,
`InternalSubsetReader.Markup.cs`, and `InternalSubsetReader.Notations.cs` under `src/System.Text.Xml/Dtd`. The relocated reader `PROVENANCE.md`, reader `DOTNET-LICENSE.txt`
and runtime `src/System.Text.Xml/DOTNET-LICENSE.txt` are required too. The retired experimental
project and external compile links are no longer live requirements. SDK source inclusion under
Core compiles the reader once; tree retention does not authorize a missing listed file.
Bytes, modes and tree membership remain checked at the existing stage and terminal fences.

The same source fence retains `src/System.Text.Xml/Internal/Writer` as
`writer-source-pins.json`, also within the runtime-source membership fence. The exact
`CoreUtf8XmlWriter.cs` is required as a regular, non-symlink file. The old linked
writer path and experimental project are historical; Core compiles the owned source once.
The bounded direct-constructor profile remains for fixtures and conformance tools.
Physical source closure is not source-to-PE or behavioral proof. Existing package byte
oracles, 22 markers and negative line counts remain unchanged. No new package dependency,
extra DLL or notice requirement is introduced.

Core must contain exactly one root `DOTNET-LICENSE.txt`, byte-equal to **both** source notices.
A nested notice is not a substitute. Existing unique-ZIP-member, DLL/layout, nuspec identity,
README, description, repository, dependency, selected DLL/PDB and terminal checks are retained;
the analyzer gains no notice requirement or new dependency. These remain trusted-filesystem
consistency checks, not source-to-PE provenance, execution evidence or publication approval.

Historical original fixture-delivery plan (before Writer relocation): extend
`tests/common/mod.rs::package_inputs` with the 12 reader files, reader project/provenance/notice,
linked writer file and writer project, and runtime notice; extend `tests/cli.rs::package`
with the matching root Core notice only.
Those paths are relative to `tools/stx-workflow`. Existing mocks currently omit these inputs
and must be updated before expecting their old success or downstream-failure paths. Retain all
old assertions/oracles. Add missing/wrong-kind/symlink required-input controls, source byte/mode/
membership mutation controls across stages and terminal acceptance, immediate `bin`/`obj`
exclusion controls, and missing/nested/duplicate/mismatched package notice controls (including
each source notice independently). Then run the affected Rust tests and separate tool build,
and the coordinator-selected real package profiles on matching reviewed inputs. No test
authorship, test execution, build, package execution, W1 or deployment change is part of this
source-only task.

## ZIP security pin

The tool pins `zip =9.0.5` with default features disabled and only `deflate` enabled,
covering the five dependency alert ranges tracked in [#21](https://github.com/ChaseDRedmon/System.Text.Xml/issues/21).
Its shared ZIP guard explicitly validates local/central header consistency as well as native directory
counts before corpus extraction, source-archive validation or package inspection. This is opt-in in the
dependency; the version bump alone is not that enforcement. Fallible entry names propagate errors.
Existing path, symlink, size, CRC/hash and no-overwrite checks remain. `libc =0.2.186` is the minimum
compatible pin required by zip's target-specific nix dependency; Rust 1.93 remains the tool minimum.
This is a tooling dependency fix, not a reproduced library RCE or full filesystem sandbox claim.

## Commands

| Command | Purpose |
|---|---|
| `verify-packages NEW_DIR [--configuration Release\|Debug] [--consumer-configuration Release\|Debug] [--package-version major.minor.patch-preview.N]` | Validate runtime/analyzer packages and local-only consumer restore/build/run, including both negative controls; omission retains `0.0.0-local`. |
| `verify-warning-consumers NEW_DIR --dotnet-root PATH --illink-analyzer PATH --core PATH --generator PATH --jq PATH [--timeout-seconds 180]` | Once-only offline W1 compiler/SARIF gate over the live additive warning fixtures; no target execution. |
| `fetch-conformance [--self-test]` | Download the pinned W3C corpus using installed `curl`, verify SHA-256 and validate/extract locally; never overwrite a corpus. |
| `capture DIR LABEL TIMEOUT_SECONDS -- PROGRAM ARGS...` | Once-only subprocess capture, reusable for tests, builds and inspections. |
| `check-trx FILE COUNT ABSOLUTE_CODE_BASE NEW.json` | Require exact all-passed counters, complete unique result/definition/entry links and validated method metadata; save identities exclusively. |
| `compare-trx OLD.json NEW.json ADDITIONS.json RESULT.json` | Retain every old identity unchanged and permit only the specified qualified-method addition counts; save acceptance exclusively. |
| `inventory NEW.json` | Inventory loose `.py`/`.pyw` source and `.pyc`/`.pyo` bytecode files with relative paths, sizes, SHA-256 and Unix modes; skip `.git`, Rust `target` and symlinks. No source execution. |
| `archive-python INVENTORY.json NEW.zip` | Preserve the exact validated inventory, then read every entry back and validate CRC, SHA-256 and mode. |
| `remove-archived-python INVENTORY.json ARCHIVE.zip NEW_RECEIPT.json --confirm` | Explicit cleanup only after migration review and verification. Validate every archive/source pair, reserve both receipt paths, then remove only those individually named files. |

Capture creates exclusive attempt, process-group, raw stdout/stderr and terminal files. Ordinary
nonzero status is returned to package verification so its expected negative controls can be checked.
The `capture` CLI itself exits nonzero for a failing command or timeout. No command retries automatically.
Streams are copied to disk before strict UTF-8 decoding; package logs are derived views. Even after a
successful leader exit, remaining inherited-group writers are terminated and both streams must drain
within five seconds before acceptance. The leader remains unreaped through the last numeric group
signal, then cleanup disarms before stream/terminal I/O. This requires exclusive reaping (no
SIGCHLD auto-reap or competing waiters) and Unix `waitid(WNOWAIT)` semantics; Linux libc is the
source-checked profile, not a blanket portability claim. JSON contents and containing directories,
raw placeholders before spawn, and completed raw files before successful terminal return are synced.
Callers own directory creation; capture syncs the existing directory and all ancestors before spawn,
covering newly created parents on a trusted stable filesystem supporting directory fsync. Sync
errors fail closed without retry, preserving partial evidence; no atomic/crash/transient guarantee.
All started readers are reconciled under one five-second drain deadline even after a stream error.
An unresolved writer fails closed explicitly; partial evidence is not a quiescence claim.
Stream files have no disk-byte cap. Escaped sessions,
universal process-tree quiescence, crash-atomic receipts and disk-failure-proof cleanup are not claimed.

TRX checking supports native VSTest's UTF-8, default-namespace, unprefixed ASCII XML-name profile;
attribute/text values may contain Unicode. DTDs and processing instructions are rejected. It is not
a general XML API or XSD validator. `codeBase` must exactly match the supplied absolute path before
only that field is excluded from identity comparison. The additions file maps `Namespace.Class.Method`
to its exact number of new test IDs. Comparison validates both identity-report shapes; raw TRX and
native process receipts remain the underlying evidence, not replaceable by an edited JSON report.

The archive commands operate on a trusted, stable local filesystem, not a race-proof sandbox.
Cleanup leaves directories intact. A reserved `PENDING_NOT_COMPLETED` terminal is not success;
inspect a partial attempt rather than replaying it. The ZIP guard checks the native central-directory
count before the zip crate's deduplicated name index is trusted, including ZIP64 size-only promotion.

## Offline warning-consumer gate (#94)

With an already built tool and matching current Core/generator Release DLLs **and sibling PDBs**:

```sh
tools/stx-workflow/target/release/stx-workflow --root /absolute/checkout \
  verify-warning-consumers /absolute/existing-parent/new-warning-evidence \
  --dotnet-root /absolute/dotnet \
  --illink-analyzer /absolute/cache/microsoft.net.illink.tasks/10.0.8/analyzers/dotnet/cs/ILLink.RoslynAnalyzer.dll \
  --core /absolute/checkout/src/System.Text.Xml/bin/Release/net10.0/System.Text.Xml.dll \
  --generator /absolute/checkout/src/System.Text.Xml.SourceGeneration/bin/Release/net10.0/System.Text.Xml.SourceGeneration.dll \
  --jq /usr/bin/jq --timeout-seconds 180
```

Provision inputs locally before the gate. This command does not build inputs, restore, install,
probe PATH for substitutes, download, retry, or wire hosted CI. The bounded Linux/Unix profile is
SDK10.0.300 (csc5.6.0-2.26230.102), runtime10.0.8, all167 net10.0 reference DLLs from pack10.0.8,
ILLink10.0.8 and C#14. SDK/runtime metadata, required files and actual compiler-version output are
checked. Every compile uses `dotnet exec --fx-version 10.0.8 --roll-forward Disable .../csc.dll
-noconfig @.../compile.rsp`. Flags are required, absolute and unique; the timeout is a positive
integer in seconds. Unsafe response-file paths (control characters, quotes, backslashes, `@`, comma,
semicolon or parent components) reject rather than escape. Spaces/Unicode are supported. NEW_DIR
may be relative to the caller, but its parent must exist; NEW_DIR itself must not exist, including
symlinks, and must be disjoint from pinned input trees. Pinned trees reject symlinks/special entries.

The exclusive evidence directory owns mode0700 HOME/CLIHOME/TMP directories. Each compiler/jq
invocation passes through `/usr/bin/env -i` with the recorded allowlist, not merely capture's
inherited-environment `envs`. Capture still supplies owned-group termination, per-process timeout,
raw stdout/stderr and argv/cwd/exit receipts. This clears the executed tools' environment, not the
wrapper's startup environment, arbitrary analyzer permissions, OS-library dependencies or a sandbox.

Once each: current negative must exit1/noDLL and pass the unchanged exact jq checker with migrated oracle (52 IL2026 +
52 IL3050); positive uses the selected actual generator, must emit its context source and exit0/DLL;
analysis-disabled compiles NegativeConsumer without analyzers and must exit0/DLL. All SARIFs use
independently constructed source URIs. Five derivative malformed/line/ID/missing/duplicate controls
must reject. Selected PE/PDB and fixture bytes are retained before compilation; full profile pins,
response files, expectations, compiled PE/PDB/generated/SARIF bytes and pre-inspection manifests stay
in NEW_DIR. All pinned inputs and compiler outputs are postchecked, including tree membership.
These are local byte/mode-consistency checks, not authentication or automatic source-to-PE provenance.

`summary.json` separates intended-negative passes, zero-exit compilations, process attempts/completions,
artifacts and zero target/serialization executions. Failure preserves earlier/partial outputs and
leaves dependent stages UNRUN; inspect the directory, never replay or clean it automatically. An I/O
failure can leave incomplete receipts. Successful compilation is not serializer execution, AOT,
trim-clean linking, package acceptance or full project completion. Phase1 source implementation is
not execution evidence; independent production review precedes phase2 tests and authorized gates.

Verification selection: W1 native compiler+jq and bounded failure controls; locked offline Rust
argument/checker tests then a separate tool build after functional review. The coordinator selects
V1 binding/annotation/regression tests and separate solution build at the final gate. D1/G1/P1/X1/B1
are excluded absent a changed guarantee. See the [warning fixture recipe](../../tests/System.Text.Xml.WarningConsumers/README.md)
and [engineering workflow notes](../../docs/ENGINEERING.md).

## Migration inventory and evidence

Initial inspection found 548 Python source files: `tools/fetch-conformance.py`,
`tools/verify-packages.py`, `tests/test_verify_packages.py`, and 545 historical/unexecuted
programs under ignored `artifacts/`. Exact current paths and hashes must come from `inventory`,
not this as-of count. A subsequent scan also found one historical `.pyc` cache; bytecode is
included in the cleanup inventory rather than left as a Python execution dependency.
Maintained workflow behavior is ported; historical programs are archived, not translated
into new executable commit/publication producers.

The two C# package fixtures preserve the Python literals byte-for-byte, including their leading
newlines. Rust unit tests cover validators and capture/archival failure paths; CLI integration tests
use a fake `dotnet` and are **not** .NET execution evidence. Real package-profile checks remain a
separate verification gate. Historical JSON, raw streams, TRX, DLL and corpus evidence are retained.
Old evidence references to loose Python paths describe their original epochs; relocation does not
change an old failure into a success or revalidate old input manifests.

The completed local migration removed all 549 inventoried files; the post-cleanup inventory
contains zero Python sources or bytecode. Original paths, bytes and modes remain in local gitignored archive paths:

- `artifacts/rust-workflow-migration-20261107T003000Z/python-removal-inventory.json`
- `artifacts/rust-workflow-migration-20261107T003000Z/original-python-sources.zip`
- `artifacts/rust-workflow-migration-20261107T003000Z/source-cleanup.completed.json`

These are local ignored evidence, not published artifacts. Verification includes 23 passing
Rust tests after removal, a separate release build, the corpus path self-check, and four real
package/consumer configuration profiles (36 .NET commands: 28 zero exits and eight expected
negative controls). The profiles use existing library DLLs, not a new source-to-PE check;
the unrelated pending constructor edit and full .NET solution suite are outside this claim.

Rust avoids Python interpreter startup and shares the capture/archive implementation. No measured
end-to-end speedup is claimed: .NET commands usually dominate elapsed time.
