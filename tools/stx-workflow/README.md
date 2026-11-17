# Reusable local workflows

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
| `verify-packages NEW_DIR [--configuration Release\|Debug] [--consumer-configuration Release\|Debug]` | Validate runtime/analyzer packages and local-only consumer restore/build/run, including both negative controls. |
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
within five seconds before acceptance. Stream files have no disk-byte cap. Escaped sessions,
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
contains zero Python sources or bytecode. Original paths, bytes and modes remain in:

- [Removal inventory](../../artifacts/rust-workflow-migration-20261107T003000Z/python-removal-inventory.json)
- [Original source archive](../../artifacts/rust-workflow-migration-20261107T003000Z/original-python-sources.zip)
- [Cleanup receipt](../../artifacts/rust-workflow-migration-20261107T003000Z/source-cleanup.completed.json)

These are local ignored evidence, not published artifacts. Verification includes 23 passing
Rust tests after removal, a separate release build, the corpus path self-check, and four real
package/consumer configuration profiles (36 .NET commands: 28 zero exits and eight expected
negative controls). The profiles use existing library DLLs, not a new source-to-PE check;
the unrelated pending constructor edit and full .NET solution suite are outside this claim.

Rust avoids Python interpreter startup and shares the capture/archive implementation. No measured
end-to-end speedup is claimed: .NET commands usually dominate elapsed time.
