# CoreXml Pre-Deployment & Release Checklist

Use this checklist before cutting any `CoreXml` release (`0.x.y` or `1.0.0+`). Every stage is command-backed and maps to actual repository gates across all **52 `src/*` projects** (**51** packable NuGet packages: 50 on `net10.0`, all 51 including `net11.0`-only `CoreXml.Compression` on `net11.0`).

> **Scope note:** Do not conflate source review, compilation, unit tests, external package consumption, and trimmed/NativeAOT execution. Each stage below produces distinct evidence. Never bump `<Version>`, promote `PublicAPI.Unshipped.txt`, push tags, or publish packages without explicit release approval.

---

## 1. Pre-Flight Hygiene, Milestone & Invariant Audit

- [ ] **Working tree & release branch clean:** Confirm `git status` is clean, the release branch is rebased/up to date with `main`, and all targeted GitHub milestone issues are linked (`Closes #...`) in the release PR body.
- [ ] **Core architecture & security invariants:**
  - Zero `#if NET*` preprocessor blocks in `src/` (use `.net10.cs`/`.net11.cs` suffix routing).
  - Zero `unsafe` blocks (`<AllowUnsafeBlocks>false</AllowUnsafeBlocks>`, enforced by `VerifyNoUnsafeBlocksInSrc`), zero `stackalloc` (`CXMS002`), `ArrayPool<T>.Return` clears everywhere (`CXMS001`, with `CoreXml.Internal.ZeroingArrayPool` as the sole audited `CryptographicOperations.ZeroMemory` helper), no constant-`false` `zeroBuffersOnDispose` (`CXMS003`), explicit `TimeSpan` timeouts on `Regex` (`CXMS004`), deterministic pooled disposal & failure-path unwind invariants (`CXMS005`–`CXMS010`, `CA2213`), and `BannedApiAnalyzers` (`RS0030`) clean.
  - Strong-name signing enabled (`CoreXml.snk`, `PublicKeyToken=cb1b1974a756f606`, enforced by `VerifyStrongNameInSrc`) with `0` `CS8002` suppressions.
  - Zero runtime NuGet dependencies in `CoreXml`, `CoreXml.SourceGeneration`, and `CoreXml.Cryptography`.
- [ ] **Public API & analyzer baseline audit:**
  - Inspect all `PublicAPI.Unshipped.txt` and `AnalyzerReleases.Unshipped.md` files for accidental leaks, duplicate overloads, or unreviewed public types.
  - Confirm `PublicAPI.Shipped.txt` has zero breaking removals (`RS0017`).
- [ ] **Locked NuGet restore & vulnerability audit (`NuGetAuditMode=all`, `NuGetAuditLevel=low`):**
  ```sh
  dotnet restore CoreXml.slnx -p:RestoreLockedMode=true -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low
  dotnet restore CoreXml.CoreWCF.slnx -p:RestoreLockedMode=true -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low
  dotnet restore CoreXml.Benchmarks.slnx -p:RestoreLockedMode=true -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low
  dotnet restore CoreXml.Samples.slnx -p:RestoreLockedMode=true -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low
  dotnet restore tests/CoreXml.BclParity.Tests/CoreXml.BclParity.Tests.csproj -p:RestoreLockedMode=true -p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low
  ```
- [ ] **SDK & runtime parity check:** Confirm `dotnet --version` selects the `global.json` pinned `.NET 11` SDK (`11.0.101`) and `dotnet --list-sdks` / `dotnet --list-runtimes` include `.NET 10.0.405` / `10.0.16` and `11.0.1`.

---

## 2. Multi-Solution Builds (`Debug` & `Release`, 0 Warnings / 0 Errors)

All five solutions and the standalone BCL parity harness must build with **`0` warnings** and **`0` errors** (`TreatWarningsAsErrors=true`, `Meziantou.Analyzer`, `AnalysisLevel=latest-recommended`, `PublicApiAnalyzers`, `BannedApiAnalyzers`, and `CoreXml.InternalAnalyzers`):

```sh
for cfg in Release Debug; do
  dotnet build CoreXml.Libraries.slnx -c "$cfg"
  dotnet build CoreXml.slnx -c "$cfg"
  dotnet build CoreXml.CoreWCF.slnx -c "$cfg"
  dotnet build CoreXml.Benchmarks.slnx -c "$cfg"
  dotnet build CoreXml.Samples.slnx -c "$cfg"
  dotnet build tests/CoreXml.BclParity.Tests/CoreXml.BclParity.Tests.csproj -c "$cfg"
done
```

- [ ] `Release`: 0 errors, 0 warnings across all 6 build targets.
- [ ] `Debug`: 0 errors, 0 warnings across all 6 build targets (also verifies the Debug-only conformance seam in `CoreXml.csproj`).

---

## 3. Unit, Companion, Analyzer, F# & SIMD Width-Forcing Tests

All **59 active NUnit 5 / Microsoft.Testing.Platform (MTP) test suites** (58 dual-TFM `net10.0;net11.0` + `net11.0`-only `CoreXml.Compression.Tests`) must pass with `0` failures.

> **MTP note:** Do not pass VSTest `--filter` or `--treenode-filter` flags when running NUnit MTP projects locally; run the full project (or use `dotnet test --project ... -c Release -f net10.0 --no-build`).

- [ ] **Core, serialization, source generation, HTTP & analyzer suites (`Release` and `Debug`):**
  ```sh
  for proj in \
    tests/CoreXml.Tests/CoreXml.Tests.csproj \
    tests/CoreXml.Serialization.Tests/CoreXml.Serialization.Tests.csproj \
    tests/CoreXml.SourceGeneration.Tests/CoreXml.SourceGeneration.Tests.csproj \
    tests/CoreXml.Http.Tests/CoreXml.Http.Tests.csproj \
    tests/CoreXml.Analyzers.Tests/CoreXml.Analyzers.Tests.csproj; do
    dotnet test --project "$proj" -c Release --no-build
    dotnet test --project "$proj" -c Debug --no-build
  done
  ```
- [ ] **All companion, F#, query/validation, JSON, cryptography, security, vertical, and compression suites (`Release`, `net10.0` & `net11.0`):**
  - Run every test project listed in `.github/workflows/ci.yml` (`companion-suites`) across both `net10.0` and `net11.0`, plus `tests/CoreXml.Compression.Tests/CoreXml.Compression.Tests.csproj` on `net11.0`.
- [ ] **Process-isolated SIMD width-forcing test matrix (`Release` and `Debug`):**
  ```sh
  bash tools/stx-workflow/run-simd-matrix.sh -c Release
  bash tools/stx-workflow/run-simd-matrix.sh -c Debug
  ```

---

## 4. Integration, ASP.NET Core, CoreWCF, Real-World Interop & Runnable Samples E2E

- [ ] **Integration & ASP.NET Core MVC formatters (`Release` and `Debug`):**
  ```sh
  for cfg in Release Debug; do
    dotnet test --project tests/CoreXml.Integration.Tests/CoreXml.Integration.Tests.csproj -c "$cfg" --no-build
    dotnet test --project tests/CoreXml.AspNetCore.Tests/CoreXml.AspNetCore.Tests.csproj -c "$cfg" --no-build
  done
  ```
- [ ] **CoreWCF SOAP, MTOM/XOP, WS-Security/XUA & real-world interop parity (Firely FHIR R4, CoreWCF/WCF, ISO 20022, SAML 2.0, XMLDSig, OpenXML):**
  ```sh
  for tfm in net10.0 net11.0; do
    dotnet test --project tests/CoreXml.CoreWCF.Tests/CoreXml.CoreWCF.Tests.csproj -c Release -f "$tfm" --no-build
    dotnet test --project tests/CoreXml.CoreWCF.Security.Tests/CoreXml.CoreWCF.Security.Tests.csproj -c Release -f "$tfm" --no-build
    dotnet test --project tests/CoreXml.Interop.Tests/CoreXml.Interop.Tests.csproj -c Release -f "$tfm" --no-build
  done
  ```
- [ ] **E2E ASP.NET Core & CoreWCF integration harness verification (functional, no timings):**
  ```sh
  dotnet run --project benchmarks/CoreXml.IntegrationBenchmarks/CoreXml.IntegrationBenchmarks.csproj -c Release -- --e2e-verify
  ```
- [ ] **All 6 runnable `samples/` execute cleanly on `net10.0` and `net11.0`:**
  ```sh
  for tfm in net10.0 net11.0; do
    for proj in \
      samples/CoreXml.AspNetCore.Sample/CoreXml.AspNetCore.Sample.csproj \
      samples/CoreXml.CoreWCF.Sample/CoreXml.CoreWCF.Sample.csproj \
      samples/CoreXml.CoreWCF.WsSecurity.Sample/CoreXml.CoreWCF.WsSecurity.Sample.csproj \
      samples/CoreXml.CryptoAndVerticals.Sample/CoreXml.CryptoAndVerticals.Sample.csproj \
      samples/CoreXml.NativeAot.Sample/CoreXml.NativeAot.Sample.csproj \
      samples/CoreXml.Streaming.Sample/CoreXml.Streaming.Sample.csproj; do
      dotnet run --project "$proj" -c Release -f "$tfm" --no-build
    done
  done
  ```

---

## 5. W3C XML 1.0/1.1 Conformance Corpus & BCL Parity

- [ ] **Verify pinned W3C 20130923 corpus archive SHA-256** (`corpus/w3c-20130923/original.zip`, gitignored; never unpack duplicate copies per worktree):
  ```sh
  echo "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb  corpus/w3c-20130923/original.zip" | sha256sum -c -
  ```
  *(If absent on a fresh machine, fetch once with `cargo run --locked --release --manifest-path tools/stx-workflow/Cargo.toml -- fetch-conformance --keep-archive "$PWD/corpus/w3c-20130923/original.zip"`.)*
- [ ] **Run spec-derived XML 1.0 4e/5e conformance & full W3C corpus suites:**
  ```sh
  export STX_XML5_CORPUS_ROOT="$PWD/corpus/w3c-20130923/xmlconf"
  export STX_XML5_CORPUS_ARCHIVE="$PWD/corpus/w3c-20130923/original.zip"
  dotnet test --project tests/CoreXml.Conformance.Tests/CoreXml.Conformance.Tests.csproj -c Release --no-build
  dotnet test --project tests/CoreXml.Corpus.Tests/CoreXml.Corpus.Tests.csproj -c Release --no-build
  ```
- [ ] **Run isolated BCL `System.Xml` parity suite (`net10.0` & `net11.0`) and verify intentional divergence ledger (`DIV-01`–`DIV-10`):**
  ```sh
  for tfm in net10.0 net11.0; do
    dotnet test --project tests/CoreXml.BclParity.Tests/CoreXml.BclParity.Tests.csproj -c Release -f "$tfm" --no-build
  done
  ```

---

## 6. Fuzzing & Security Regression Gate

- [ ] **Permanent fuzz & security regression suite (`net10.0` & `net11.0`):**
  ```sh
  dotnet test --project tests/CoreXml.FuzzRegressions/CoreXml.FuzzRegressions.csproj -c Release --no-build
  ```
- [ ] **11-target / 8-corpus in-process fuzz smoke sweep (0 findings):**
  ```sh
  tools/CoreXml.Fuzzing/run-fuzz.sh smoke
  ```
- [ ] **Extended mutation/SharpFuzz sweep** (required after parser, tokenizer, crypto, container, or decompression changes; see [Engineering Workflow — Fuzzing Runbook](ENGINEERING.md#fuzzing-and-security-audit-runbook)).
- [ ] **Analyzer & internal memory-safety test suite (`CoreXml.Analyzers.Tests`, `CXMS001`–`CXMS010`, `CXML*`, `CXMLG*`):**
  ```sh
  dotnet test --project tests/CoreXml.Analyzers.Tests/CoreXml.Analyzers.Tests.csproj -c Release --no-build
  ```

---

## 7. Packaging, External Consumers, Trimmed JIT & NativeAOT Execution

- [ ] **Workflow & benchmark tooling unit tests (Rust + Python, 0 warnings):**
  ```sh
  cargo test --locked --release --manifest-path tools/stx-workflow/Cargo.toml
  python3 -I -B -m unittest discover -s tools/stx-workflow -p 'test_*.py' -v
  python3 -I -B -m unittest discover -s tools/benchmarks -p 'test_*.py' -v
  ```
- [ ] **Rust `verify-packages` gate (Core + SourceGeneration `.nupkg`, negative diagnostics, cross-configuration consumer checks):**
  ```sh
  verify_tmp="$(mktemp -d)"
  tools/stx-workflow/target/release/stx-workflow verify-packages "$verify_tmp/rel-rel" --configuration Release --consumer-configuration Release
  tools/stx-workflow/target/release/stx-workflow verify-packages "$verify_tmp/rel-dbg" --configuration Release --consumer-configuration Debug
  rm -rf "$verify_tmp"
  ```
- [ ] **51-package external consumer verification on both SDKs (`10.0.405` & `11.0.101`, bundled & standalone analyzers, plain + SOAP CoreWCF consumers, `.snupkg`, XML docs, README link hygiene):**
  ```sh
  pkg_tmp="$(mktemp -d)"
  python3 -I -B tests/CoreXml.PublishSmoke/verify_packages.py "$pkg_tmp/release" "$HOME/.nuget/packages"
  rm -rf "$pkg_tmp"
  ```
- [ ] **Trimmed JIT (`TrimMode=full`) & NativeAOT (`PublishAot=true`) execution gate (`AotGate.csproj`, 0 trim/AOT/analyzer warnings, exact `PASS aot-gate`):**
  ```sh
  aot_tmp="$(mktemp -d)"
  for tfm in net10.0 net11.0; do
    for mode in jit aot; do
      dir="$aot_tmp/$tfm-$mode"
      props=(-p:PublishTrimmed=true -p:TrimMode=full)
      if [ "$mode" = "aot" ]; then props=(-p:PublishAot=true); fi
      dotnet publish tests/CoreXml.PublishSmoke/AotGate.csproj \
        -c Release -f "$tfm" -r linux-x64 --self-contained true \
        "${props[@]}" --artifacts-path "$dir/artifacts" -o "$dir/run"
      output="$("$dir/run/AotGate" "$mode")"
      printf '%s\n' "$output"
      grep -Fxq "PASS aot-gate" <<< "$output"
    done
  done
  rm -rf "$aot_tmp"
  ```

---

## 8. Benchmarks & Performance Regression Check

- [ ] **Serializer benchmark fixture correctness checks (all 7 modes, no timings):**
  ```sh
  bench="benchmarks/CoreXml.Benchmarks/bin/Release/net10.0/CoreXml.Benchmarks.dll"
  for flag in --verify-only --verify-generated-utf8 --bdn-verify --cold-flat-verify --cold-nested-verify --nested-retention-verify --token-peak-verify; do
    dotnet "$bench" "$flag"
  done
  ```
- [ ] **Performance benchmark runs (when serializer, reader/writer, crypto, CoreWCF, or FHIR hot paths changed):**
  - Core serializer & DOM microbenchmarks (`benchmarks/CoreXml.Benchmarks`)
  - E2E ASP.NET Core MVC & CoreWCF SOAP throughput (`benchmarks/CoreXml.IntegrationBenchmarks`)
  - Firely SDK FHIR R4 parity & throughput (`benchmarks/CoreXml.Fhir.Benchmarks`)
  - Cross-language PubMed scan (`benchmarks/CoreXml.PubMedBenchmarks`, verify Rust companion builds with `cargo check --locked --release --manifest-path benchmarks/CoreXml.PubMedBenchmarks/rust/Cargo.toml`)
- [ ] Record measured numbers, SDK/runtime versions, and hardware baseline in [docs/BENCHMARKS.md](BENCHMARKS.md) and [README.md](../README.md) without extrapolating unmeasured scenarios.

---

## 9. Documentation, READMEs, Wiki & Release Notes Sync

- [ ] **Top-level docs updated for the release version:**
  - [README.md](../README.md) (version badge/line, highlights, performance table, package counts, test suite count)
  - [CHANGELOG.md](../CHANGELOG.md) (new `[X.Y.Z]` section with Added / Security / Performance / Fixed / Changed and linked issues/PRs)
  - [SECURITY.md](../SECURITY.md) (version reference and updated default security posture controls)
  - [CONTRIBUTING.md](../CONTRIBUTING.md) (SDK pins, test suite counts, build commands)
- [ ] **Docs hub & guides updated:**
  - [docs/README.md](README.md), [docs/FEATURES.md](FEATURES.md), [docs/PACKAGES.md](PACKAGES.md), [docs/CONFORMANCE.md](CONFORMANCE.md), [docs/BENCHMARKS.md](BENCHMARKS.md), [docs/ENGINEERING.md](ENGINEERING.md), [docs/MIGRATION.md](MIGRATION.md), [docs/CRYPTOGRAPHY.md](CRYPTOGRAPHY.md), [docs/REGULATED-HARDENING.md](REGULATED-HARDENING.md), [docs/analyzers/README.md](analyzers/README.md), and [samples/README.md](../samples/README.md).
- [ ] **Packed `src/*/README.md` hygiene:** Zero relative Markdown links (only `https://`, `http://`, `mailto:`, or `#anchor`), verified automatically by `verify_packages.py` and `release.yml`.
- [ ] **GitHub Wiki sync (when enabled):**
  1. Check repository wiki status: `gh api repos/ChaseDRedmon/CoreXml --jq '{has_wiki, default_branch}'`.
  2. If the wiki is initialized (`git ls-remote https://github.com/ChaseDRedmon/CoreXml.wiki.git` returns refs), clone to a temporary directory outside the checkout, sync Home / Getting Started / Migration / Security / Benchmarks / Release summary pages to match `docs/` and `README.md`, review `git diff`, push to `CoreXml.wiki.git`, and remove the temporary clone.
  3. If the wiki has not been initialized yet in GitHub UI, note it in the release summary or initialize the Home page first if desired.

---

## 10. Final Release Cut & Post-Release Verification (Explicit Approval Required)

> **STOP:** Execute this stage **only** after explicit user approval to bump versions, merge into `main`, tag, and publish.

- [ ] **Version bump & API baseline promotion:**
  - Promote `PublicAPI.Unshipped.txt` → `PublicAPI.Shipped.txt` and `AnalyzerReleases.Unshipped.md` → `AnalyzerReleases.Shipped.md` per the release policy (verify `0` warnings / `0` errors after promotion).
  - Update `<Version>` in `Directory.Build.props` to `X.Y.Z`.
- [ ] **Full PR CI matrix 100% green on release PR:**
  - Confirm `verify-complete` passes with every required job green: `changes`, `corewcf-adapter`, `companion-suites`, `cross-platform-sanity (windows-2025)`, `cross-platform-sanity (macos-15)`, `aspnetcore-adapter (Release & Debug)`, `test-build (Release & Debug)`.
- [ ] **Merge release branch to `main` & verify post-merge workflows:**
  - Squash-merge (or merge per branch rules) into `main`.
  - Wait for both `verify` (`ci.yml`) and `dependency-submission` (`dependency-submission.yml`) on `main` to pass 100%.
- [ ] **Tag & trigger `.github/workflows/release.yml`:**
  - Create and push annotated tag `vX.Y.Z` on the verified `main` commit.
  - Monitor all 3 jobs of `release.yml`:
    1. `pack-and-verify`: 51 `.nupkg`, 49 `.snupkg`, XML docs, README link hygiene, `SHA256SUMS.txt`, SLSA build provenance attestations (`actions/attest-build-provenance`).
    2. `publish-nuget`: NuGet.org Trusted Publishing via OIDC (`NuGet/login`) pushing all 51 packages + 49 symbol packages.
    3. `publish-github-release`: Draft-first GitHub Release with all 101 assets (`51 .nupkg` + `49 .snupkg` + `SHA256SUMS.txt`).
- [ ] **Post-release hygiene:**
  - Update the GitHub Release body with structured release notes matching `CHANGELOG.md` (and verify no inaccurate certification or blanket parity claims).
  - Spot-check provenance with `gh attestation verify <pkg>.nupkg --repo ChaseDRedmon/CoreXml --source-digest <commit> --signer-workflow ChaseDRedmon/CoreXml/.github/workflows/release.yml`.
  - Close any milestone issues that were not auto-closed by the release PR and close the GitHub Milestone.
  - Delete retired release branches and temporary worktrees after verifying no uncommitted work remains.
