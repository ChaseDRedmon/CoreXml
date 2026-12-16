# P17 Tier 1 & XML Cryptography Benchmark Record (`#707`–`#710`, `#720`)

- **Pinned Commit:** `a1cff1c6` (`main`, post-PRs `#721`, `#722`, `#723`)
- **Host & Runtimes:** Linux (CachyOS, x64, 24 logical CPUs), OpenSSL 4.1.1, SDK `11.0.101`, runtimes `.NET 10.0.8` (`SignedXml 10.0.0.0`) and `.NET 11.0.1` (`SignedXml 11.0.0.0`, `IdentityModel 8.25.0.0`)
- **Historical References:**
  - P16 platform baseline: [docs/evidence/p16/baseline-681.md](../p16/baseline-681.md)
  - P16 streaming Exc-C14N milestone (`224,702×` on `.NET 11` / `253,012×` on `.NET 10` allocation reduction vs. `XmlDsigExcC14NTransform`): [docs/evidence/p16/canonicalization-684-305.md](../p16/canonicalization-684-305.md)
  - P16 release qualification before/after summary: [docs/evidence/p16/qualification-691.md](../p16/qualification-691.md)
- **Unit Convention:** Binary size units throughout (`1 KiB = 1,024 B`, `1 MiB = 1,048,576 B`).

---

## 1. Headline README-Ready Benchmarks (`16.63 MiB` Clinical XML & SOAP 1.2)

### A. `System.Text.Xml.Cryptography` vs. Platform `System.Security.Cryptography.Xml` (`16.63 MiB` `clinical-16mb`, `17,436,973 B`)

| Operation | Runtime | Platform (`XmlDocument` / `SignedXml` / `XmlDsigExcC14NTransform`) | `System.Text.Xml.Cryptography` (`a1cff1c6`) | Speedup | Allocation Reduction |
| --- | --- | ---: | ---: | ---: | ---: |
| **Streaming Exc-C14N + SHA-256** (`Utf8Canonicalizer.ComputeDigest`) | `.NET 11.0.1` | `382.32 ms` · **`674.16 MiB`** (`706,912,584 B`, `4,333 Gen0/1k`) | **`84.76 ms` · `2.81 KiB` (`2,882 B`, `0 Gen0`)** | **4.51× faster** | **245,285× less alloc** *(224,702× in `#684`)* |
| **Streaming Exc-C14N + SHA-256** (`Utf8Canonicalizer.ComputeDigest`) | `.NET 10.0.8` | `448.46 ms` · **`674.17 MiB`** (`706,913,525 B`, `4,333 Gen0/1k`) | **`82.99 ms` · `2.81 KiB` (`2,882 B`, `0 Gen0`)** | **5.40× faster** | **245,286× less alloc** *(253,012× in `#684`)* |
| **Enveloped XMLDSig Verify** (`XmlEnvelopedSignature.Verify`) | `.NET 11.0.1` | `789.95 ms` · **`906.90 MiB`** (`950,952,400 B`, `6,333 Gen0/1k`) · `1,076.7 MiB` RSS | **`240.52 ms` · `25.85 KiB` (`26,472 B`, `0 Gen0`) · `432.5 MiB` RSS** | **3.28× faster** | **35,923× less alloc** *(2.49× lower RSS)* |
| **Enveloped XMLDSig Verify** (`XmlEnvelopedSignature.Verify`) | `.NET 10.0.8` | `874.50 ms` · **`906.90 MiB`** (`950,952,336 B`, `6,000 Gen0/1k`) · `1,266.7 MiB` RSS | **`234.39 ms` · `25.89 KiB` (`26,512 B`, `0 Gen0`) · `516.8 MiB` RSS** | **3.73× faster** | **35,869× less alloc** *(2.45× lower RSS)* |

> **Why allocations dropped by >245,000× (C14N) and up to 35,923× (full XMLDSig verify):**
> 1. **P16 (`#684`):** Replaced DOM + UTF-16 `XmlDsigExcC14NTransform` (`674.16–674.17 MiB` of node/string/buffer churn on a `16.63 MiB` document) with streaming UTF-8 `Utf8Canonicalizer` over `Utf8XmlReader` + depth-rewound pooled `Utf8ByteArena` feeding a 4 KiB chunk directly into `IncrementalHash` (**`2.81 KiB`**, **`0 Gen0`**, **`224,702×–253,012×` less allocation in `#684`**; **`245,285×–245,286×`** on `a1cff1c6`).
> 2. **P17 Tier 1 (`#707`–`#710`):** Eliminated the remaining `78.45 MiB` (`82,257,096 B`) of per-element/per-attribute UTF-16 `string` allocations inside `XmlSecurityPreflight.Analyze` by introducing public pooled `Utf8XmlNamespaceResolver`, `Utf8XmlReader.TokenStartIndex`, `Utf8XmlReader.TryUnescapeUtf8`, and `struct ElementFrame`. That crushed preflight from **`78.45 MiB` → `11.61 KiB` (`6,919×` less)** and drove full `XmlEnvelopedSignature.Verify` on `16.63 MiB` down from **`78.46 MiB` → `25.85 KiB`** (**`3,108×` less than P16, `35,923×` less than Platform `SignedXml`**).

---

## 2. Scaling Across Document Sizes (`4 KiB` → `16.63 MiB`, `.NET 11.0.1`)

| Workload | Wire Size | `XmlSecurityPreflight` (p50 / alloc) | `Utf8Canonicalizer` (p50 / alloc) | `XmlEnvelopedSignature.Verify` (p50 / alloc) | Platform `SignedXml` Verify (p50 / alloc) | Verify Gain vs. Platform |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `clinical-4k` | `6,121 B` | `173.0 µs` / **`11.61 KiB`** | `152.5 µs` / **`2.77 KiB`** | **`619.9 µs` / `25.85 KiB`** (`0 Gen0`) | `1,004.1 µs` / `385.5 KiB` | **1.62× faster · 14.9× less alloc** |
| `clinical-64k` | `69,933 B` | `1,161.7 µs` / **`11.61 KiB`** | `624.7 µs` / **`2.77 KiB`** | **`1.09 ms` / `25.70 KiB`** (`0 Gen0`) | `9.64 ms` / `3.75 MiB` | **8.86× faster · 149.4× less alloc** |
| `clinical-1mb` | `1,091,561 B` | `4.36 ms` / **`11.61 KiB`** | `5.31 ms` / **`2.76 KiB`** | **`14.97 ms` / `25.69 KiB`** (`0 Gen0`) | `40.36 ms` / `56.84 MiB` | **2.70× faster · 2,265× less alloc** |
| `clinical-16mb` | `17,436,973 B` | `68.13 ms` / **`11.61 KiB`** | `84.76 ms` / **`2.81 KiB`** | **`240.52 ms` / `25.85 KiB`** (`0 Gen0`) | `789.95 ms` / `906.90 MiB` | **3.28× faster · 35,923× less alloc** |
| `enveloping-xml-4k` | `6,059 B` | — | — | **`176.0 µs` / `27.27 KiB`** (`0 Gen0`) | `749.3 µs` / `370.6 KiB` | **4.26× faster · 13.6× less alloc** |
| `detached-binary-16mb` | `16,777,216 B` | — | — | **`7.37 ms` (`>2.1 GiB/s`) / `23.88 KiB`** (`0 Gen0`, 1-pass `Stream`) | N/A (not 1-pass streaming in `SignedXml`) | **Constant O(1) streaming memory** |

Notice that across a **2,849× increase in document size** (`5.98 KiB` → `16.63 MiB`), `XmlSecurityPreflight` stays flat at **`11,888 B` (`11.61 KiB`)**, `Utf8Canonicalizer` stays flat at **`2,830–2,882 B` (`2.76–2.81 KiB`)**, and full `XmlEnvelopedSignature.Verify` stays flat at **`26,309–26,473 B` (`25.7–25.9 KiB`)** with **`0 Gen0` collections**!

---

## 3. P16 Qualified → P17 Tier 1 Before/After Progression (`.NET 11.0.1`)

| Workload / Stage | P16 Qualified (`#691`) | P17 Tier 1 (`a1cff1c6`) | P17 Tier 1 Improvement |
| --- | ---: | ---: | ---: |
| `XmlSecurityPreflight.Analyze` (`clinical-16mb`) | `78.45 MiB` (`82,257,096 B`) | **`11.61 KiB` (`11,888 B`, `0 Gen0`, `68.13 ms`)** | **6,919× less allocation** |
| `XmlEnvelopedSignature.Verify` (`clinical-16mb`) | `247.1 ms` / `78.46 MiB` / `691 MiB` RSS | **`240.5 ms` / `25.85 KiB` (`0 Gen0`) / `432.5 MiB` RSS** | **3,108× less alloc · 258.5 MiB lower RSS** |
| `XmlEnvelopedSignature.Verify` (`clinical-1mb`) | `15.78 ms` / `4.93 MiB` | **`14.97 ms` / `25.69 KiB` (`0 Gen0`)** | **196.5× less alloc · 1.05× faster** |
| `XmlEnvelopedSignature.Sign` (`clinical-1mb`) | `14.12 ms` p50 / `7.00 MiB` | **`12.73 ms` p50 / `1.06 MiB` (`0 Gen0`)** | **6.59× less alloc · 1.11× faster (p50)** |
| `XmlEnvelopedSignature.Verify` (`xua-saml-envelope`) | `618.9 µs` p50 / `55.1 KiB` | **`609.3 µs` p50 / `28.21 KiB` (`28,891 B`, `0 Gen0`)** | **1.95× less alloc · faster (p50)** |
| `WsSecuritySoapProtector` (`SignedOnly` protect) | `875.3 µs` p50 / `223.6 KiB` *(mean `945.2 µs`)* | **`763.4 µs` p50 / `111.6 KiB` (`114,283 B`, `0 Gen0`)** *(mean `777.4 µs`)* | **2.00× less alloc · 1.15× faster p50** *(1.22× mean)* |
| `WsSecuritySoapProtector` (`SignedOnly` validate) | `685.0 µs` p50 / `331.4 KiB` *(mean `753.7 µs`)* | **`529.8 µs` p50 / `148.6 KiB` (`152,149 B`, `0 Gen0`)** *(mean `539.4 µs`)* | **2.23× less alloc · 1.29× faster p50** *(1.40× mean)* |
| `WsSecuritySoapProtector` (`SignThenEncrypt` protect) | `1,098.2 µs` p50 / `350.3 KiB` *(mean `1,135.5 µs`)* | **`967.0 µs` p50 / `222.7 KiB` (`228,045 B`, `0 Gen0`)** *(mean `997.0 µs`)* | **1.57× less alloc · 1.14× faster p50** *(1.14× mean)* |
| `WsSecuritySoapProtector` (`SignThenEncrypt` validate) | `1,343.3 µs` p50 / `453.3 KiB` *(mean `1,412.8 µs`)* | **`1,167.5 µs` p50 / `246.0 KiB` (`251,874 B`, `0 Gen0`)** *(mean `1,185.3 µs`)* | **1.84× less alloc · 1.15× faster p50** *(1.19× mean)* |
| `XuaSamlAssertionValidator` (`SingleVerify`, `7,055 B`) | `958.6 µs` mean / `135.2 KiB` | **`953.3 µs` mean (`949.9 µs` p50) / `117.0 KiB` (`119,796 B`, `0 Gen0`)** | **1.16× less alloc** |

### `.NET 10.0.8` Verification Parity (`a1cff1c6`)
- `clinical-16mb` `stx-utf8-preflight`: **`66.34 ms` / `11,912 B` (`11.63 KiB`, `0 Gen0`)** (`6,905×` less alloc vs. P16)
- `clinical-16mb` `stx-exc-c14n-sha256`: **`82.99 ms` / `2,882 B` (`2.81 KiB`, `0 Gen0`)** vs. platform `448.46 ms` / `706,913,525 B` (**`5.40×` faster, `245,286×` less alloc**)
- `clinical-16mb` `stx-enveloped-verify`: **`234.39 ms` / `26,512 B` (`25.89 KiB`, `0 Gen0`)** vs. platform `874.50 ms` / `950,952,336 B` (**`3.73×` faster, `35,869×` less alloc**)
- `soap12-iti55-signed-only`: protect **`830.6 µs` / `114,307 B` (`111.6 KiB`, `0 Gen0`)**, validate **`622.8 µs` / `152,309 B` (`148.7 KiB`, `0 Gen0`)**
- `soap12-iti55-sign-then-encrypt`: protect **`1,048.4 µs` / `228,125 B` (`222.8 KiB`, `0 Gen0`)**, validate **`1,314.7 µs` / `252,114 B` (`246.2 KiB`, `0 Gen0`)**
- `detached-binary-16mb` `stx-detached-stream-verify`: **`8.37 ms` / `24,571 B` (`24.00 KiB`, `0 Gen0`)** (`stx-detached-pipe-verify`: **`8.02 ms` / `24,939 B`**)

---

## 4. Reproducing These Measurements

```bash
dotnet run -c Release -f net10.0 \
  --project benchmarks/System.Text.Xml.Cryptography.Benchmarks/System.Text.Xml.Cryptography.Benchmarks.csproj \
  -- --stages-only --stage-csv artifacts/p17-tier1/stages-net10.csv

dotnet run -c Release -f net11.0 \
  --project benchmarks/System.Text.Xml.Cryptography.Benchmarks/System.Text.Xml.Cryptography.Benchmarks.csproj \
  -- --stages-only --stage-csv artifacts/p17-tier1/stages-net11.csv
```
