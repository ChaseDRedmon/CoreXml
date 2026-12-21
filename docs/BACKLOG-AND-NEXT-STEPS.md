# Backlog & Next-Steps Assessment

**Package Baseline:** `0.1.0-preview.1` across **51** `src/*` projects / **50** packable NuGet packages (`47` targeting `net10.0;net11.0`, `System.Text.Xml.Compression` targeting `net11.0`, and `2` Roslyn analyzer/generator packages, SDK `11.0.101`).

This assessment records the remaining open backlog workstreams, repository and CI/release-readiness gaps, and the recommended execution order for what comes next.

---

## 1. Open Backlog Workstreams

| Workstream | Priority | Current Status & Readiness |
|---|---|---|
| Provenance & ownership: signed commits/tags, OpenTimestamps (OTS) anchoring, and release build attestations | **High** *(pre-release / supply-chain)* | **Partially implemented locally; CI/policy incomplete.** `tools/stx-workflow/provenance.py` and [docs/PROVENANCE.md](PROVENANCE.md) implement local SSH-signed tag/checkpoint/release verification (`SHA256SUMS.txt` + `source.tar`), but [release.yml](../.github/workflows/release.yml) does not yet emit GitHub Actions OIDC/SLSA build attestations (`actions/attest-build-provenance`), repository commit/tag signing policy enforcement is not automated, and OpenTimestamps (`.ots`) anchoring remains external/manual. |
| Backlog: CoreWCF SOAP XML <-> gRPC bridge & native XML `Marshaller<T>` | **Low** *(deferred feature expansion)* | **Deferred.** No blocking dependency on the shipped XML/SOAP/CoreWCF stack. |
| Backlog: Descriptor-driven and source-generated inline XML <-> Protobuf bridge | **Low** *(deferred feature expansion)* | **Deferred.** Same post-preview integration expansion track as the CoreWCF SOAP XML <-> gRPC bridge. |
| Backlog: W3C XSD 1.1 support | **Low** *(demand-driven)* | **Deferred.** `System.Text.Xml.Schema` covers streaming W3C XSD 1.0; XPath 2.0 assertion foundations live in `System.Text.Xml.XPath2`. |

---

## 2. Repository & Release-Readiness Gaps

### Priority 0 — Supply-Chain Attestations & Preview Publication

- **`release.yml` coverage:** [`.github/workflows/release.yml`](../.github/workflows/release.yml) packs and verifies all **50** packable packages (`47` multi-targeted + `Compression` + `2` analyzer/generator packages), and `verify_packages.py` validates external package consumption.
- **Supply-chain attestations:** Adding `actions/attest-build-provenance` and automated signed release tag enforcement remains pending before public `0.1.0-preview.1` publication on NuGet.org.

### Priority 1 — Public API & Analyzer Release Freezing (`pre-1.0` Gate)

1. **Empty `PublicAPI.Shipped.txt` and `AnalyzerReleases.Shipped.md` baselines:** All runtime packages keep symbols in `PublicAPI.Unshipped.txt` (and analyzer/generator rules in `AnalyzerReleases.Unshipped.md`) while at `0.1.0-preview.1`. Promoting entries into `Shipped` baselines is a hard prerequisite before any stable `1.0` freeze so `Microsoft.CodeAnalysis.PublicApiAnalyzers` enforces compatibility.
2. **Core `CS1591` XML documentation suppression:** Companion runtime packages enforce `CS1591` as an error under `TreatWarningsAsErrors=true`; completing remaining core XML doc comments and removing `<NoWarn>CS1591</NoWarn>` from `System.Text.Xml.csproj` is required before `1.0`.

### Priority 2 — Hardware SIMD & Dedicated Benchmark CI (`docs/PERFORMANCE.md`)

- **Unmeasured physical AVX-512 & ARM64 hardware:** Local physical measurements come from an x64 AVX2 host (AMD Ryzen 9 5900X). Physical **AVX-512** and **ARM64** throughput numbers remain **unmeasured** (covered functionally via fallback modes).
- **Dedicated-hardware benchmark CI:** Automated dedicated-hardware benchmark runner integration remains unprovisioned.

### Priority 2 — Cryptography Lifecycle & Standards Boundaries

- **Shipped XML security & companion suites:** `System.Text.Xml.Cryptography` ships RSA-SHA256/384/512, RSASSA-PSS-SHA256/384/512, ECDSA-SHA256/384/512, ECDH-ES (`HKDF-SHA256/384/512` + `AES-128/256-KW` with EC curve floor enforcement), `dsig11:DEREncodedKeyValue`, URI-keyed provider extensibility (`XmlCryptoProviderSet`), and strict classical presets (`RSA >= 3072`, `P-384/P-521`, `SHA-384/512`, `AES-256-GCM`) across `Cryptography`, `Saml2`, `CoreWCF.Security`, `Cryptography.XAdES`, and `As4` (see [CRYPTOGRAPHY.md](CRYPTOGRAPHY.md)).
- **Rolling deprecation & post-quantum roadmap:** Follow the 4-stage lifecycle (`Stage 0 Preview -> Stage 1 Active -> Stage 2 Deprecated -> Stage 3 Evicted to Legacy`) documented in [CRYPTOGRAPHY.md](CRYPTOGRAPHY.md) across `1.0 -> 2.0 -> 3.0` aligned with NIST IR 8547 and CNSA 2.0.
- **Schema & C14N boundaries:** `Utf8Canonicalizer` supports Exc-C14N 1.0, C14N 1.0, and C14N 1.1; `System.Text.Xml.Schema` supports streaming **W3C XSD 1.0**; core `XmlSchemaProjection.Export` stays scoped to flat single-namespace write contracts.
- **F# Discriminated Unions:** Reflection-only on `net10.0` and `net11.0` with zero compile-time `FSharp.Core` dependency (not trim/NativeAOT-safe).
- **Intentional BCL `System.Xml` divergences (`DIV-01`..`DIV-10`):** Permanently preserved ([BCL-PARITY-TRIAGE.md](BCL-PARITY-TRIAGE.md)).

---

## 3. Recommended Prioritized Sequence

| Priority | Workstream | Concrete Finish Condition |
|---|---|---|
| **1 (Priority 0 / Priority 1)** | **Close supply-chain attestations in `release.yml`** | Add `actions/attest-build-provenance` for all 50 `.nupkg`/`.snupkg` artifacts, enforce signed release tags (`v*`), and document OTS / `gh attestation verify` workflow outputs. |
| **2 (Priority 1)** | **Publish `0.1.0-preview.1`** | Execute preview package publication from a verified signed tag once attestations are in place. |
| **3 (Priority 1)** | **Resolve core `CS1591` & freeze `1.0` PublicAPI baselines** | Document remaining core public APIs and remove `<NoWarn>CS1591</NoWarn>` from `System.Text.Xml.csproj`; promote reviewed APIs and analyzer/generator rules from `Unshipped` to `Shipped` at `1.0`. |
| **4 (Priority 2)** | **Physical AVX-512 / ARM64 SIMD benchmark qualification** | Capture `--simd-bdn` and `--e2e` baselines on physical AVX-512 and ARM64 hosts. |
| **5 (Priority 2 / Priority 3)** | **Rolling PQ crypto & demand-driven standards** | Graduate opt-in `ML-DSA` / `ML-KEM` packages through `1.0 -> 2.0 -> 3.0`, keep legacy interop isolated in `System.Text.Xml.Cryptography.Legacy`, and revisit XSD 1.1 and gRPC/Protobuf bridges on adopter demand. |
