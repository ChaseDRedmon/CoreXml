# P16.1 Baseline: XML Cryptography Allocations, Peak Memory, and E2E SOAP Costs (#681)

- **Milestone:** P16 (`#680` / `#681`)
- **Pinned Baseline Commit:** `65b66792` (`main`, immediately after `#682` merged)
- **Host & Runtimes:** Linux (CachyOS, x64, 24 logical CPUs), OpenSSL 4.1.1, SDK `11.0.101`, runtimes `.NET 10.0.8` and `.NET 11.0.1`
- **Platform Packages Measured:** `System.Security.Cryptography.Xml` (`10.0.0.0` / `11.0.0.0`), `Microsoft.IdentityModel.Tokens.Saml` `8.25.0`, `CoreWCF` `1.9.2`
- **Raw Exports (gitignored):** `artifacts/p16-681-baseline-v2/{stages,e2e}-net{10,11}.csv`
- **Unit Convention:** Binary size units throughout (`1 KiB = 1,024 B`, `1 MiB = 1,048,576 B`); exact byte counts match the raw CSVs.

---

## 1. Reproduction Commands

Stage and E2E suites run in separate processes (`--stages-only` / `--e2e-only`) so large document stage allocations do not contaminate CoreWCF loopback peak-memory or RSS measurements:

```bash
dotnet build benchmarks/System.Text.Xml.Cryptography.Benchmarks/System.Text.Xml.Cryptography.Benchmarks.csproj -c Release
mkdir -p artifacts/p16-681-baseline-v2

# .NET 10.0.8 baseline (isolated stage and E2E processes)
dotnet benchmarks/System.Text.Xml.Cryptography.Benchmarks/bin/Release/net10.0/System.Text.Xml.Cryptography.Benchmarks.dll \
  --stages-only --fixtures tools/XuaVerification/fixtures \
  --stage-csv artifacts/p16-681-baseline-v2/stages-net10.csv
dotnet benchmarks/System.Text.Xml.Cryptography.Benchmarks/bin/Release/net10.0/System.Text.Xml.Cryptography.Benchmarks.dll \
  --e2e-only --fixtures tools/XuaVerification/fixtures \
  --e2e-csv artifacts/p16-681-baseline-v2/e2e-net10.csv

# .NET 11.0.1 baseline (isolated stage and E2E processes)
dotnet benchmarks/System.Text.Xml.Cryptography.Benchmarks/bin/Release/net11.0/System.Text.Xml.Cryptography.Benchmarks.dll \
  --stages-only --fixtures tools/XuaVerification/fixtures \
  --stage-csv artifacts/p16-681-baseline-v2/stages-net11.csv
dotnet benchmarks/System.Text.Xml.Cryptography.Benchmarks/bin/Release/net11.0/System.Text.Xml.Cryptography.Benchmarks.dll \
  --e2e-only --fixtures tools/XuaVerification/fixtures \
  --e2e-csv artifacts/p16-681-baseline-v2/e2e-net11.csv
```

---

## 2. Cold Key Import vs. Warm Provider Operations (`.NET 10.0.8` / `.NET 11.0.1`)

Sign and verify rows run over a deterministic 600-byte payload (`SHA-256: 277f872a2452b2107bf050002df32bb79ec2603a8e741d45abc4e01d4690dd14`) using freshly generated ephemeral keys; cold key import rows hash the exported PEM certificate/SPKI bytes, and OAEP encrypt/decrypt rows hash the 32-byte CEK and 256-byte wrapped ciphertext respectively:

| Key Type | Operation | `.NET 10.0.8` p50 (µs) | `.NET 11.0.1` p50 (µs) | Alloc (B/op, net10 / net11) |
| --- | --- | ---: | ---: | ---: |
| RSA-2048 | Cold `X509Certificate2.CreateFromPem` (1,061 B PEM) | 37.6 | 27.8 | 1,287 / 1,287 |
| RSA-2048 | Cold `RSA.ImportFromPem` (450 B SPKI) | 16.0 | 17.3 | 550 / 494 |
| RSA-2048 | Warm `SignData` (PKCS#1 SHA-256, 600 B) | 461.5 | 456.7 | 348 / 352 |
| RSA-2048 | Warm `VerifyData` (PKCS#1 SHA-256, 600 B) | **15.7** | **15.5** | **61 / 61** |
| RSA-2048 | Warm `Encrypt` (OAEP-SHA256, 32 B CEK) | 16.9 | 16.7 | 290 / 290 |
| RSA-2048 | Warm `TryDecrypt` (OAEP-SHA256, 256 B) | 462.4 | 457.4 | **16 / 16** |
| RSA-3072 | Cold `RSA.ImportFromPem` (624 B SPKI) | 16.7 | 17.5 | 550 / 494 |
| RSA-3072 | Warm `SignData` / `VerifyData` (600 B) | 1,413.4 / 30.8 | 1,396.2 / 30.3 | 497 / 62 (both) |
| ECDSA P-256 | Cold `ECDsa.ImportFromPem` (177 B SPKI) | 19.3 | 30.1 | 740 / 582 |
| ECDSA P-256 | Warm `SignData` / `VerifyData` (600 B) | 18.3 / 50.2 | 17.8 / 49.3 | 154 / 1,282 (both) |

**Key takeaway:** Raw cryptographic verification (`RSA-2048 VerifyData`) costs only **15.5 µs and 61 B/op**, and `RSA.TryDecrypt` (OAEP-SHA256) costs **16 B/op**. Everything else in XML signature verification is XML parsing, DOM construction, and canonicalization overhead.

---

## 3. Signed XUA SAML 2.0 Stage Breakdown & Double-Verification Cost

Fixture: `tools/XuaVerification/fixtures/intact.xml` wrapped in the SOAP 1.2 envelope (`7,055 B` UTF-8, `SHA-256: c922497323ec3f5147a1d4b368236f346a9b866c976fec7ca90b841e62e017f7`; `14,104 B` UTF-16 equivalent, `SHA-256: 3b49ba670c0066d216ba531b515c3cd002baff7119f62f4e1b06a384aabca2a5`):

| Stage | `.NET 10.0.8` p50 (µs) | `.NET 11.0.1` p50 (µs) | Alloc (B/op, net11) | Notes |
| --- | ---: | ---: | ---: | --- |
| `stx-utf8-preflight` (`#682`) | 316.1 | 223.4 | 39,834 (38.9 KiB) | Full DTD/quota/ID/structure/Base64 check |
| `xmldoc-load` (UTF-8 / UTF-16) | 122.1 / 123.8 | 106.8 / 107.5 | 73,090 / 76,883 | BCL `XmlDocument` DOM materialization |
| `signedxml-check-only` | 694.0 | 650.2 | **305,886 (298.7 KiB)** | **42× slower & 5,015× more alloc than RSA verify** |
| `identitymodel-saml2-validate-only` | 441.9 | 409.3 | **122,670 (119.8 KiB)** | Re-verifies XMLDSig internally (2nd verify) |
| `full-reference-double-verify` (`tools/XuaVerification`) | 1,361.0 | 1,251.3 | **503,490 (491.7 KiB)** | `XmlDocument` + `SignedXml` + `Saml2SecurityTokenHandler` |
| `xmldoc-plus-saml2-single-verify` | 602.1 | 549.5 | **196,686 (192.1 KiB)** | Isolates redundant `SignedXml` cost (**2.3× CPU, 2.56× alloc**) |

---

## 4. Document Scaling Matrix (4 KiB → 16 MiB, `.NET 11.0.1`)

Workloads are constructed lazily in ascending size order with full heap compaction between workloads so peak managed heap (`peak_managed_mib`) and process working set (`peak_rss_mib`) reflect each workload cleanly:

| Workload | Wire (B) | `stx-utf8-preflight` (p50 / alloc) | `xmldoc-load` (p50 / alloc) | `platform-exc-c14n-sha256` (p50 / alloc) | `platform-xmldoc+signedxml` (p50 / alloc / peak MiB) | `aes256-gcm-decrypt` (p50 / alloc) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `soap-body-iti55` | 4,984 | 155.5 µs / 30.7 KiB | 77.6 µs / 55.6 KiB | 272.4 µs / 205.6 KiB | 734.5 µs / 340.5 KiB / 13.65 MiB | 3.3 µs / 104 B |
| `clinical-4k` | 6,121 | 208.0 µs / 34.9 KiB | 76.2 µs / 46.6 KiB | 284.2 µs / 217.7 KiB | 825.1 µs / 385.6 KiB / 15.44 MiB | 3.0 µs / 104 B |
| `ns-wide-64ns-48attr` | 26,898 | 1,807.1 µs / 169.7 KiB | 805.9 µs / 258.6 KiB | 3,495.5 µs / 1.15 MiB | 10.32 ms / 1.88 MiB / 58.98 MiB | 6.7 µs / 110 B |
| `clinical-64k` | 69,933 | 1,826.6 µs / 328.9 KiB | 1,302.0 µs / 331.6 KiB | 9,542.4 µs / 2.71 MiB | 16.55 ms / 3.75 MiB / 61.41 MiB | 18.1 µs / 80 B |
| `clinical-1mb` | 1,091,561 | 39.24 ms* / 4.92 MiB | 6.18 ms / 4.59 MiB | 25.72 ms / **42.19 MiB** | 46.71 ms / **56.84 MiB** / 100.17 MiB | 200.1 µs / 94 B |
| `clinical-16mb` | 17,436,973 | 86.52 ms / 78.45 MiB | 115.70 ms / 72.83 MiB | 390.73 ms / **674.17 MiB** | 839.29 ms / **906.90 MiB** / 727.05 MiB (1,300.0 MiB RSS) | **3.20 ms / 498 B** |

*Notes:*
- On `clinical-1mb`, contiguous `stx-utf8-preflight` hit transient JIT tier-up variance (`39.24 ms` p50 on `.NET 11.0.1`, `35.61 ms` on `.NET 10.0.8`), whereas the immediately following `stx-utf8-preflight-segmented-4k` run measured `6.54 ms` (`.NET 11.0.1`) / `6.61 ms` (`.NET 10.0.8`) with identical `4.92 MiB` (`5,155,820` vs `5,155,929 B`) allocations.
- Across all workloads, 4 KiB segmented streaming (`stx-utf8-preflight-segmented-4k` and `xmldoc-load-segmented-4k`) changed allocations by `< 250 B` on preflight and allocated up to `11.9 KiB` less on `XmlDocument.Load`.
- UTF-16 equivalent inputs matched UTF-8 managed allocations within ~1.5% (`345.5 KiB` vs `340.5 KiB` on `soap-body-iti55`, `386.1 KiB` vs `385.6 KiB` on `clinical-4k`).
- AES-256-GCM wire sizes add 28 B (`12 B` nonce + `16 B` tag), decrypting `16.63 MiB` in `3.20 ms` (`5.08 GiB/s`, `498 B` on `.NET 11.0.1`; `3.47 ms`, `346 B` on `.NET 10.0.8`) with `279.64 MiB` peak managed heap driven solely by the pinned plaintext/ciphertext buffers.

---

## 5. End-to-End CoreWCF Signed XUA Loopback (Stock vs. Reflection vs. Source-Gen)

Isolated `--e2e-only` processes over `~7,158 B` SOAP 1.2 + WS-Addressing 1.0 + signed SAML 2.0 envelopes (`peak_managed_mib` / `peak_rss_mib` stayed within `21.4–56.8 MiB` managed and `139.4–190.3 MiB` RSS across all rows):

| Route | Scenario | Concurrency | `.NET 10.0.8` req/s (p50 ms) | `.NET 11.0.1` req/s (p50 ms) | Verify p50 Share (net10 / net11) | Alloc (B/req, net10 / net11) |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| `stock` | `accepted-intact` | 1 | 464.3 (2.069) | 525.2 (1.817) | 1.557 ms (75%) / 1.374 ms (76%) | 628,547 / 628,612 (613.9 KiB) |
| `stock` | `accepted-intact` | 4 | 1,636.9 (2.173) | 2,072.7 (1.694) | 1.668 ms (77%) / 1.255 ms (74%) | 630,087 / 629,899 (615.1 KiB) |
| `reflection` | `accepted-intact` | 1 | 446.5 (2.134) | 422.2 (2.376) | 1.564 ms (73%) / 1.709 ms (72%) | 586,128 / 586,241 (572.5 KiB) |
| `reflection` | `accepted-intact` | 4 | 1,863.6 (1.982) | 1,468.8 (2.573) | 1.468 ms (74%) / 1.938 ms (75%) | 587,331 / 587,089 (573.3 KiB) |
| `generated` | `accepted-intact` | 1 | 494.9 (2.008) | 401.2 (2.417) | 1.489 ms (74%) / 1.815 ms (75%) | 586,723 / 586,654 (572.9 KiB) |
| `generated` | `accepted-intact` | 4 | 1,844.7 (2.007) | 1,417.6 (2.619) | 1.492 ms (74%) / 2.008 ms (77%) | 587,852 / 587,964 (574.2 KiB) |
| `generated` | `rejected-tampered` | 1 | 807.8 (1.150) | 519.0 (1.789) | 1.023 ms (89%) / 1.660 ms (93%) | 396,361 / 396,293 (387.0 KiB) |
| `generated` | `rejected-tampered` | 4 | 3,032.2 (1.181) | 1,883.0 (1.941) | 1.055 ms (89%) / 1.820 ms (94%) | 396,341 / 396,147 (386.9 KiB) |

*Measurement note:* Per-request allocations are deterministic within `< 250 B/req` across both runtimes for each route/concurrency (`C=4` adds `~0.8–1.5 KiB/req` over `C=1`), with `572–574 KiB/req` on `System.Text.Xml` routes vs. `614–615 KiB/req` on stock BCL `XmlSerializer` (`[XmlSerializerFormat]`), and `387 KiB/req` on tampered rejections. Single-run loopback latency varies across isolated processes due to desktop CPU frequency/scheduler jitter, while the verification share of total p50 latency remains consistently **72–77%** on accepted requests and **89–94%** on tampered rejections.

---

## 6. Justified Optimizations for `#683`–`#687`

1. **Streaming UTF-8 Exclusive C14N into `IncrementalHash` (`#684`, highest leverage):** Platform `XmlDsigExcC14NTransform` + `SignedXml` allocates **54.5× wire size** (`56.84 MiB` at `1.04 MiB`, `906.90 MiB` / `727.05 MiB` peak managed heap / `1,300 MiB` RSS at `16.63 MiB`) — **74.3%** of which is `XmlDsigExcC14NTransform` alone (`674.17 MiB`). Replacing it with a streaming `Utf8XmlReader` → `IncrementalHash` canonicalizer eliminates both `XmlDocument` and the full canonical buffer, targeting **>100× allocation reduction** on large signed clinical documents.
2. **Eliminate XUA Double-Verification (`#687`):** On signed XUA SOAP requests, verification consumes **72–77% of E2E latency** and **86% of accepted request allocations** (`491.7 KiB` of `573 KiB`). Eliminating the redundant `SignedXml` + `Saml2SecurityTokenHandler` double-verify (once `#684`/`#687` prove equivalent target binding, digest, trust, and SAML policy checks) removes `~299 KiB/req` and `~650 µs/req` immediately.
3. **Zero-String Fast Path in `XmlSecurityPreflight` (follow-up with `#684`):** Current `XmlSecurityPreflight.Analyze` already beats `XmlDocument.Load` on `16.63 MiB` latency (`86.52 ms` vs `115.70 ms` on `.NET 11.0.1`; `77.84 ms` vs `92.76 ms` on `.NET 10.0.8`), but allocates `~4.7×` wire size (`78.45 MiB` at `16.63 MiB`) due to per-element `string` getters (`GetLocalName`/`GetPrefix`/`GetString`) and `ElementFrame` class instances. Switching to `struct` frames and UTF-8 `ReadOnlySpan<byte>` comparisons will cut preflight allocations to near-zero.
4. **AES-256-GCM Content Encryption (`#686`) Needs Zero Custom Crypto:** Platform `AesGcm` already runs at **5.08 GiB/s (`3.20 ms` for `16.63 MiB`, `498 B` alloc)** and `RSA.TryDecrypt` (OAEP-SHA256) allocates just **16 B/op**. `#686` should wrap platform `AesGcm` and `RSAEncryptionPadding.OaepSHA256` with bounded pooled buffers and strict failure/zeroing semantics rather than custom primitives.
