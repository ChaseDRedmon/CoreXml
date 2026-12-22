# System.Text.Xml engineering instructions

- Read [docs/FEATURES.md](docs/FEATURES.md), [docs/CONFORMANCE.md](docs/CONFORMANCE.md), [docs/BENCHMARKS.md](docs/BENCHMARKS.md), [docs/ENGINEERING.md](docs/ENGINEERING.md), and [CONTRIBUTING.md](CONTRIBUTING.md). GitHub issues and milestones are the authoritative task tracker.
- **Core architecture invariants:**
  - Keep core parsing, writing, serialization, cryptography, and Roslyn-generated code on `System.Text.Xml`'s owned UTF-8/UTF-16 engines (no `System.Xml.XmlReader`/`XmlWriter` or `SignedXml` runtime delegation in core/crypto; isolated opt-in BCL contract/interop adapters only).
  - Keep zero runtime NuGet dependencies in `System.Text.Xml` and `System.Text.Xml.SourceGeneration`.
  - Keep zero `#if NET*` preprocessor blocks in `src/`; use `.net10.cs` / `.net11.cs` file-suffixed partials per [docs/ENGINEERING.md](docs/ENGINEERING.md).
  - Preserve secure defaults (`AllowDtd = false`, bounded quotas, fail-closed profiles), `PublicApiAnalyzers` baselines (`PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt`), `TreatWarningsAsErrors=true`, and `netstandard2.0` compatibility in `System.Text.Xml.Analyzers` and `System.Text.Xml.CodeFixes`.
- **Change workflow & review:**
  - Use an isolated Git worktree for each independently owned feature, keeping production code and fixtures under exclusive ownership.
  - Before integration, compute a patch receipt with `bash tools/stx-workflow/review-diff.sh WORKTREE FULL_BASE_COMMIT [EXPECTED_SHA256]` and obtain an independent review of the exact candidate (re-check the digest after commit, before merging).
  - Follow the verification matrix: run targeted regression tests, `System.Text.Xml.slnx`, `System.Text.Xml.CoreWCF.slnx`, and `System.Text.Xml.Benchmarks.slnx` builds (`0` errors, `0` warnings), and package/trimmed/NativeAOT execution checks when affected. Do not conflate source review, compilation, package consumption, and NativeAOT execution.
- **W3C conformance corpus:**
  - Use one pinned W3C XML 1.0/1.1 test-suite archive at `corpus/w3c-20130923/original.zip` (gitignored) and verify its SHA-256 against the project pin. Tests requiring files use its shared read-only extraction at `corpus/w3c-20130923/xmlconf` via `STX_XML5_CORPUS_ROOT`. Do not unpack duplicate copies per worktree.
- **Hygiene & safety:**
  - Do not inspect secrets, credentials, or unrelated host paths; do not publish packages, cut releases, change branch protection, or perform destructive cleanup without explicit approval.
  - Clean up temporary outputs and retired worktrees after confirming they have no uncommitted or needed work.
  - Respect explicit pause/stop instructions and avoid claiming certification, complete `System.Xml` parity, or general AOT safety beyond documented tested profiles.
