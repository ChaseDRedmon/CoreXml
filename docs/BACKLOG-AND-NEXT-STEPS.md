# Backlog & Next-Steps Assessment

**Baseline:** `ChaseDRedmon/System.Text.Xml` `main` @ `088d9ea5` (post-Milestones `#30` (`P28`) and `#31` (`P29`); GitHub milestones `#1`–`#31` closed; `0` open pull requests; `3` open GitHub issues).  
**Package Baseline:** `0.1.0-preview.1` across **15** `src/*` projects / **14** packable NuGet packages (`13` targeting `net10.0`, all `14` targeting `net11.0`, SDK `11.0.101`).

This assessment records the remaining open GitHub backlog, repository and CI/release-readiness gaps observed on `main`, and the recommended execution order for what comes next.

---

## 1. Live Open GitHub Issues

| Issue | Title | Priority | Current Status & Readiness |
|---|---|---|---|
| [**`#660`**](https://github.com/ChaseDRedmon/System.Text.Xml/issues/660) | Provenance & ownership: signed commits/tags, OpenTimestamps (OTS) anchoring, and release build attestations | **High** *(pre-release / supply-chain)* | **Partially implemented locally; CI/policy incomplete.** `tools/stx-workflow/provenance.py` and [docs/PROVENANCE.md](PROVENANCE.md) implement local SSH-signed tag/checkpoint/release verification (`SHA256SUMS.txt` + `source.tar`), but [release.yml](../.github/workflows/release.yml) does not yet emit GitHub Actions OIDC/SLSA build attestations (`actions/attest-build-provenance`), repository commit/tag signing policy enforcement is not automated, and OpenTimestamps (`.ots`) anchoring remains external/manual. |
| [**`#537`**](https://github.com/ChaseDRedmon/System.Text.Xml/issues/537) | Backlog: CoreWCF SOAP XML <-> gRPC bridge & native XML `Marshaller<T>` | **Low** *(deferred feature expansion)* | **Deferred.** Open since P8; no blocking dependency on the shipped XML/SOAP/CoreWCF stack. Evaluate only after `0.1.0-preview.1` publication and CI/release parity are closed. |
| [**`#536`**](https://github.com/ChaseDRedmon/System.Text.Xml/issues/536) | Backlog: Descriptor-driven and source-generated inline XML <-> Protobuf bridge | **Low** *(deferred feature expansion)* | **Deferred.** Same post-preview integration expansion track as `#537`; no dependency blocking existing packages. |

---

## 2. Repository & Release-Readiness Gaps Observed on `main` (`088d9ea5`)

### P0 — CI & Release Workflow Coverage Parity

1. **`release.yml` packs only 5 of 14 packable packages:**  
   [`.github/workflows/release.yml`](../.github/workflows/release.yml) (lines `64–68`) currently packs only `System.Text.Xml`, `System.Text.Xml.SourceGeneration`, `System.Text.Xml.AspNetCore`, `System.Net.Http.Xml`, and `System.Text.Xml.CoreWCF`, and runs only the 2-package `stx-workflow verify-packages` check. It omits **9** packable packages:
   - `System.Text.Xml.Analyzers` (packed from `src/System.Text.Xml.CodeFixes/System.Text.Xml.CodeFixes.csproj`)
   - `System.Text.Xml.Cryptography`
   - `System.Text.Xml.CoreWCF.Security`
   - `System.Text.Xml.XPath`
   - `System.Text.Xml.Schema`
   - `System.Text.Xml.Schematron`
   - `System.Text.Xml.Compression` (`net11.0`-only)
   - `System.Text.Xml.Json`
   - `System.Text.Xml.Json.AspNetCore`
2. **`ci.yml` executes only 5 of 16 companion suites (plus `System.Text.Xml.Tests`):**  
   [`.github/workflows/ci.yml`](../.github/workflows/ci.yml) currently runs `CoreWCF.Tests`, `AspNetCore.Tests`, `Conformance.Tests`, `Http.Xml.Tests`, `Integration.Tests`, `System.Text.Xml.Tests`, `cargo test` (`stx-workflow`), the SIMD matrix, benchmark `--*-verify` gates, and the 2-package `stx-workflow verify-packages`. It omits **11 companion test suites** plus key consumer/AOT/parity gates that already pass locally (`3,665` companion tests passing in P29 Gate 1):
   - Omitted companion suites (11): `Cryptography.Tests`, `CoreWCF.Security.Tests`, `Schema.Tests`, `XPath.Tests`, `Schematron.Tests`, `Analyzers.Tests`, `Json.Tests`, `Json.AspNetCore.Tests`, `Compression.Tests`, `FSharp.Tests.fsproj`, and `FuzzRegressions`.
   - Omitted verification gates: `tests/System.Text.Xml.BclParity.Tests`, `tests/System.Text.Xml.PublishSmoke/AotGate.csproj` (`PublishTrimmed=true` / `PublishAot=true`), and the full 14-package consumer check in `tests/System.Text.Xml.PublishSmoke/verify_packages.py`.

### P1 — Public API & Analyzer Release Freezing + `CS1591` XML Docs (`pre-1.0` Gate)

1. **Empty `PublicAPI.Shipped.txt` and `AnalyzerReleases.Shipped.md` baselines:**  
   - Across all **12** runtime packages, `PublicAPI.Shipped.txt` contains `0` shipped APIs while **`4,228` API symbol lines** (`4,255` raw lines, including **`2,577` API symbol lines** in `src/System.Text.Xml/PublicAPI.Unshipped.txt`) remain in `PublicAPI.Unshipped.txt`.
   - Both `AnalyzerReleases.Shipped.md` files (`System.Text.Xml.Analyzers` and `System.Text.Xml.SourceGeneration`) are empty, with **`117` rules** (`106 STX1001–STX7016` + `11 STXG001–STXG011`) in `AnalyzerReleases.Unshipped.md`.
   - This is intentional during `0.1.0-preview.1`, but promoting entries into `PublicAPI.Shipped.txt` and `AnalyzerReleases.Shipped.md` is a hard prerequisite before any stable `1.0` API freeze so `Microsoft.CodeAnalysis.PublicApiAnalyzers` (`RS0017`) enforces binary/source compatibility.
2. **Core `CS1591` XML documentation suppression:**  
   All 12 runtime `.csproj` files enable `<GenerateDocumentationFile>true</GenerateDocumentationFile>`. Eleven companion runtime packages already enforce missing XML documentation warnings (`CS1591`) as errors under `TreatWarningsAsErrors=true`, whereas [`src/System.Text.Xml/System.Text.Xml.csproj`](../src/System.Text.Xml/System.Text.Xml.csproj) (line `11`) retains `<NoWarn>$(NoWarn);CS1591</NoWarn>`. Completing core public XML doc comments and removing that suppression is required for IntelliSense parity and `1.0` readiness.

### P1 — Pre-Release Publication & GitHub Wiki Enablement (`0.1.0-preview.1`)

- **No public NuGet publication yet:** All 14 packages remain versioned at `0.1.0-preview.1` (`Directory.Build.props`) and are verified locally rather than published on NuGet.org.
- **GitHub Wiki sync blocker (`hasWikiEnabled: false`):** `gh repo view ChaseDRedmon/System.Text.Xml` reports `hasWikiEnabled: false` even though `System.Text.Xml.wiki.git` exists remotely. Refreshed Wiki pages cannot be pushed to the live repository Wiki until the maintainer enables the Wiki in GitHub repository settings and authorizes a push.

### P2 — Hardware SIMD & Dedicated Benchmark CI (`docs/PERFORMANCE.md`)

- **Unmeasured physical AVX-512 & ARM64 hardware:** As noted in [PERFORMANCE.md](PERFORMANCE.md#pending-hardware-qualification), all local physical measurements come from an x64 AVX2 host (AMD Ryzen 9 5900X). Physical **AVX-512** (`Vector512` / `Avx512BW` / `Avx512Vbmi` / `Avx512Vbmi2`) and **ARM64** (`AdvSimd.Arm64` / `Vector64`) throughput numbers remain **unmeasured** (covered functionally via unit tests and `DOTNET_EnableAVX2=0` / `DOTNET_EnableHWIntrinsic=0` fallbacks).
- **Closed historical benchmark tracks (`#160` and `#5`):** Issues `#160` and `#5` are closed historical benchmark-harness milestones, while automated dedicated-hardware `DefaultJob` CI benchmark runner integration remains unprovisioned.

### P2 — Standards & Deferred Security / Contract Profiles

- **Post-Quantum (`ML-DSA` `#693`, `ML-KEM` `#694` / `#692`):** Intentionally research-only and disabled in stable defaults pending stabilization of `draft-eastlake-rfc9231bis-xmlsec-uris` and an independent XMLDSig/XMLEnc interoperability peer ([pq-migration-692.md](evidence/p16/pq-migration-692.md), [pq-mldsa-693.md](evidence/p16/pq-mldsa-693.md), [pq-mlkem-694.md](evidence/p16/pq-mlkem-694.md)).
- **XAdES (`#690`):** Baseline document signature profiles remain deferred until concrete workflow demand ([xades-scope-690.md](evidence/p16/xades-scope-690.md)).
- **ECDSA XMLDSig sign/verify:** `ECDsa` / `ECDSA-SHA256/384/512` is recognized in algorithm/trust-policy metadata and `XmlKeyInfoMatcher`, while `XmlEnvelopedSignature` / `XmlStreamingSignature` signing and verification remain RSA-only ([CRYPTOGRAPHY.md](CRYPTOGRAPHY.md)).
- **Schema & C14N boundaries:** `Utf8Canonicalizer` supports Exc-C14N 1.0, C14N 1.0, and C14N 1.1; `System.Text.Xml.Schema` supports streaming **W3C XSD 1.0 only (no XSD 1.1 support)**; core `XmlSchemaProjection.Export` stays scoped to flat single-namespace write contracts ([FEATURE-GUIDE.md](FEATURE-GUIDE.md#limits-and-known-gaps)).
- **F# Discriminated Unions:** Supported on `net10.0` and `net11.0` with zero compile-time `FSharp.Core` dependency, intentionally reflection-only (not trim/NativeAOT-safe; [ENGINEERING.md](ENGINEERING.md)).
- **Intentional BCL `System.Xml` divergences (`DIV-01`..`DIV-10`):** The 10 documented security and specification divergences (`AllowDtd = false`, external DTD denial, wide-BOM contradiction rejection, bounded quotas, strict XML 1.0 character validity, UTF-8 token contract, whitespace preservation, `xsi:nil` semantics, empty child namespace default, CLR root naming) and Bucket 2 legacy exclusions (`XmlAttributeOverrides`, `XmlValidatingReader`, `XslCompiledTransform`, RPC/SOAP-encoded) are permanently preserved ([BCL-PARITY-TRIAGE.md](BCL-PARITY-TRIAGE.md)).

---

## 3. Recommended Prioritized Sequence

| Priority | Workstream | Concrete Finish Condition |
|---|---|---|
| **1 (P0)** | **Expand `ci.yml` & `release.yml` to all 14 packages & 16 companion suites** | `ci.yml` runs all 16 companion test suites + `BclParity.Tests` + `AotGate.csproj` + 14-package `verify_packages.py`; `release.yml` packs and verifies all 14 packable packages (`13` on `net10.0`, `14` on `net11.0`). |
| **2 (P0/P1)** | **Close `#660` supply-chain attestations in `release.yml`** | Add `actions/attest-build-provenance` for all 14 `.nupkg`/`.snupkg` artifacts, enforce signed release tags (`v*`), and document OTS / `gh attestation verify` workflow outputs. |
| **3 (P1)** | **Enable GitHub Wiki & publish `0.1.0-preview.1`** | Maintainer enables repository Wiki (`hasWikiEnabled: true`), pushes refreshed Wiki pages, and executes preview package publication from a verified signed tag. |
| **4 (P1)** | **Resolve core `CS1591` & freeze `1.0` PublicAPI baselines** | Document remaining core public APIs and remove `<NoWarn>CS1591</NoWarn>` from `System.Text.Xml.csproj`; promote reviewed APIs and `117` analyzer/generator rules from `Unshipped` to `Shipped` at `1.0`. |
| **5 (P2)** | **Physical AVX-512 / ARM64 SIMD benchmark qualification** | Capture `--simd-bdn` and `--e2e` baselines on physical AVX-512 and ARM64 hosts (and optional dedicated `DefaultJob` benchmark runner). |
| **6 (P2/P3)** | **Demand-driven standards & deferred protocol tracks** | Revisit ECDSA XMLDSig, PQ XMLSec (`#692`–`#694`), XAdES (`#690`), and gRPC/Protobuf bridges (`#537`, `#536`) only when external demand or draft RFC stability warrants them. |
