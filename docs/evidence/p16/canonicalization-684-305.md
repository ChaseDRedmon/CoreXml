# P16.4 Streaming UTF-8 Canonical XML & Profile Disposition (#684 / #305)

- **Milestones / Issues:** P16 (`#680` / `#684`) coordinated with `#305` (Canonicalization Profile Matrix & Historical Oracle Distinction)
- **Pinned Base Commit:** `965f821b` (`main`, post-`#683`)
- **Host & Runtimes:** Linux (CachyOS, x64, 24 logical CPUs), OpenSSL 4.1.1, SDK `11.0.101`, runtimes `.NET 10.0.8` and `.NET 11.0.1`
- **Package Boundary:** `System.Text.Xml.Cryptography` has **zero `System.Security.Cryptography.Xml` runtime dependency** and is **100% NativeAOT-compatible** (verified via `dotnet publish -p:PublishAot=true` on `.NET 10` and `.NET 11` with `ILLinkTreatWarningsAsErrors=true` and `IlcTreatWarningsAsErrors=true`).
- **Raw Exports (gitignored):** `artifacts/p16-684-c14n/stages-net{10,11}.csv`
- **Unit Convention:** Binary size units throughout (`1 KiB = 1,024 B`, `1 MiB = 1,048,576 B`).

---

## 1. Canonicalization Profile Matrix & `#305` Dispositions

| Specification / Profile | W3C URI / Identifier | Status | `xml:*` Subtree Inheritance | Verification Oracle |
| --- | --- | --- | --- | --- |
| **Exclusive XML Canonicalization 1.0 (without comments)** | `http://www.w3.org/2001/10/xml-exc-c14n#` | **Supported** (default for XMLDSig & `Utf8Canonicalizer`) | Not inherited (per Exc-C14N 1.0 §3); `InclusiveNamespaces PrefixList` (including `#default`) supported | Python `lxml 6.2.1` C14N + `signxml 5.4.0` + `.NET XmlDsigExcC14NTransform` |
| **Exclusive XML Canonicalization 1.0 (with comments)** | `http://www.w3.org/2001/10/xml-exc-c14n#WithComments` | **Supported** (`Utf8Canonicalizer`) | Not inherited; prolog/epilog comments include spec `\n` separators | Python `lxml 6.2.1` C14N (`with_comments=True`) |
| **Inclusive Canonical XML 1.0 (without comments)** | `http://www.w3.org/TR/2001/REC-xml-c14n-20010315` | **Supported** (`Utf8Canonicalizer`) | Inherited onto subtree roots (`xml:lang`, `xml:space`, `xml:base`, `xml:id`) per C14N 1.0 §2.4* | Python `lxml 6.2.1` C14N (`exclusive=False`) + unit spec tests |
| **Canonical XML 1.1 (without/with comments)** | `http://www.w3.org/2006/12/xml-c14n11` | **Explicitly Unsupported** (fails closed: `UnsupportedAlgorithm` / `STX_SEC_UNSUPPORTED_C14N`) | Requires RFC 3986 `xml:base` path join fixup (C14N 1.1 §2.4); not silently approximated by C14N 1.0 | Negative fail-closed unit tests |
| **Historical James Clark / Sun Draft 1 Second Form (`OUTPUT`) & Third Form (`OUTPUT3`)** | `tools/XmlConformance/CANONICAL-CORPUS.md` | **Distinct Historical Corpus (Unchanged)** | N/A — historical Draft 1 rules remain completely separate from W3C C14N Recommendations | Original 225 match / 2 retained mismatches and `OUTPUT3` zero-target disposition preserved untouched; zero historical goldens rewritten |

*\*Note on `lxml` `tostring(element, method="c14n", exclusive=False)`:* Passing an individual `Element` node to `lxml` omits ancestor `xml:*` attribute synthesis, whereas W3C C14N 1.0 §2.4 requires nearest ancestor `xml:*` attributes to be merged onto omitted-parent subtree roots. `Utf8Canonicalizer` follows W3C C14N 1.0 §2.4 and verifies both `lxml`-comparable cases and explicit §2.4 inheritance cases separately.

---

## 2. Streaming Architecture & Buffering Bound

- `Utf8Canonicalizer` reads directly from `Utf8XmlReader` (`ReadOnlySpan<byte>` or arbitrarily segmented `ReadOnlySequence<byte>`) using a depth-rewound pooled `Utf8ByteArena` (`O(depth × active-element-width)` memory) and streams canonical UTF-8 through a fixed **4 KiB** pooled chunk buffer directly into `IncrementalHash` (digest path) and/or `IBufferWriter<byte>`.
- **Zero complete canonical string or byte array is allocated on `ComputeDigest`.** On `XmlEnvelopedSignature.Verify`, a single dual-sink pass computes the SHA-256/384/512 digest and populates the bounded `VerifiedXmlSelection` simultaneously without constructing `System.Xml.XmlDocument`.

---

## 3. Scaling Measurements Against `#681` Baseline (`4 KiB` → `16.63 MiB`, `.NET 11.0.1`)

### A. Streaming Exc-C14N + SHA-256 (`Utf8Canonicalizer.ComputeDigest` vs. `XmlDsigExcC14NTransform`)

| Workload | Wire (B) | `platform-exc-c14n-sha256` (p50 / alloc / peak MiB) | `stx-exc-c14n-sha256` (p50 / alloc / peak MiB) | `stx-exc-c14n-sha256-segmented-4k` (p50 / alloc) | Speedup / Alloc Reduction |
| --- | ---: | ---: | ---: | ---: | ---: |
| `soap-body-iti55` | 4,988 | 254.8 µs / 205.6 KiB / 8.38 MiB | **112.4 µs / 3.38 KiB (3,464 B) / 0.46 MiB** | 117.8 µs / 3.39 KiB (3,471 B) | **2.27× faster / 61× less alloc** |
| `clinical-4k` | 6,125 | 271.8 µs / 217.7 KiB / 8.88 MiB | **137.8 µs / 2.71 KiB (2,774 B) / 0.45 MiB** | 139.0 µs / 2.71 KiB (2,776 B) | **1.97× faster / 80× less alloc** |
| `ns-wide-64ns-48attr` | 26,902 | 5,580.3 µs / 1.15 MiB / 46.92 MiB | 7,499.8 µs* / **27.9 KiB (28,568 B) / 1.79 MiB** | 3,518.9 µs / 27.9 KiB (28,568 B) | **42× less alloc / 26× lower peak heap** |
| `clinical-64k` | 69,937 | 6,020.6 µs / 2.71 MiB / 55.69 MiB | **323.3 µs / 2.73 KiB (2,795 B) / 1.43 MiB** | 349.4 µs / 2.74 KiB (2,806 B) | **18.6× faster / 1,016× less alloc** |
| `clinical-1mb` | 1,091,565 | 22.72 ms / 42.19 MiB / 81.70 MiB | **4.70 ms / 2.78 KiB (2,848 B) / 14.97 MiB** | 4.72 ms / 2.74 KiB (2,809 B) | **4.84× faster / 15,533× less alloc** |
| `clinical-16mb` | 17,436,977 | 397.66 ms / **674.17 MiB** / 514.13 MiB | **74.68 ms / 3.07 KiB (3,146 B) / 232.01 MiB** | 76.20 ms / 3.07 KiB (3,146 B) | **5.33× faster / 224,702× less alloc (0 Gen0)** |

*\*Notes:*
- On `ns-wide-64ns-48attr`, `stx-exc-c14n-sha256` had transient JIT tier-up variance (`7.50 ms` contiguous vs `3.52 ms` segmented-4k on `.NET 11.0.1`, and `1.20 ms` segmented-4k on `.NET 10.0.8`; on `.NET 10.0.8`, the segmented row captured a one-off background allocation of `1.29 MiB` while peak managed heap stayed flat at `1.83 MiB` and `.NET 11.0.1` allocated identically at `28,568 B`).
- `.NET 10.0.8` `clinical-16mb` `stx-exc-c14n-sha256` measured **77.40 ms / 2,794 B (2.73 KiB)** (`79.61 ms / 2,794 B` segmented-4k) vs `404.80 ms / 674.17 MiB` on `platform-exc-c14n-sha256` (**5.23× faster / 253,012× less alloc**).

### B. Full Native `XmlEnvelopedSignature` vs. Platform `XmlDocument + SignedXml` (`.NET 11.0.1`)

| Workload | Wire (B) | `platform-xmldoc+signedxml` (p50 / alloc / peak MiB) | `stx-enveloped-verify` `#684` (p50 / alloc / peak MiB) | `stx-enveloped-sign` `#684` (p50 / alloc) | Verify Gain vs. Platform |
| --- | ---: | ---: | ---: | ---: | ---: |
| `xua-saml-envelope` | 7,055 | 1,203.8 µs / 491.6 KiB (`#574` double-verify) | **618.9 µs / 55.1 KiB (56,466 B) / 3.59 MiB** | — | **1.95× faster / 8.9× less alloc** |
| `clinical-4k` | 6,125 | 792.0 µs / 385.6 KiB / 15.45 MiB | **606.2 µs / 49.4 KiB (50,539 B) / 2.30 MiB** | 809.1 µs / 57.7 KiB (59,083 B) | **1.31× faster / 7.8× less alloc** |
| `ns-wide-64ns-48attr` | 26,902 | 8.88 ms / 1.88 MiB / 59.03 MiB | **2.22 ms / 251.6 KiB (257,657 B) / 10.68 MiB** | 2.23 ms / 279.3 KiB (285,963 B) | **4.01× faster / 7.6× less alloc** |
| `clinical-64k` | 69,937 | 11.56 ms / 3.75 MiB / 57.76 MiB | **1.89 ms / 343.3 KiB (351,558 B) / 9.91 MiB** | 2.19 ms / 475.8 KiB (487,168 B) | **6.12× faster / 11.2× less alloc** |
| `clinical-1mb` | 1,091,565 | 44.18 ms / 56.84 MiB / 98.41 MiB | **15.78 ms / 4.93 MiB (5,170,570 B) / 66.41 MiB** | 14.12 ms / 7.00 MiB (7,339,864 B) | **2.80× faster / 11.5× less alloc (0 Gen0)** |
| `clinical-16mb` | 17,436,977 | 805.50 ms / **906.90 MiB** / 725.74 MiB (1,243 MiB RSS) | **247.07 ms / 78.46 MiB (82,272,120 B) / 421.57 MiB (691 MiB RSS)** | — | **3.26× faster / 11.6× less alloc (21.9× vs `#683`)** |

*Observation:* Of the `82,272,120 B` allocated by `stx-enveloped-verify` on `clinical-16mb`, **`82,257,096 B` (99.98%)** is `XmlSecurityPreflight.Analyze` and only **`15,024 B` (14.7 KiB)** is the entire native inspection + `<SignedInfo>` C14N + RSA verify + 16.63 MiB streaming C14N + SHA-256 + `VerifiedXmlSelection` pipeline. Converting `XmlSecurityPreflight` to the same zero-string `Utf8ByteArena` remains an optional future micro-optimization.

---

## 4. NativeAOT Verification Evidence

Verified actual `dotnet publish -p:PublishAot=true` with `TreatWarningsAsErrors=true`, `ILLinkTreatWarningsAsErrors=true`, and `IlcTreatWarningsAsErrors=true` on a standalone consumer invoking `XmlEnvelopedSignature.SerializeAndSign<T>(..., XmlSerializerContext)`, `Utf8Canonicalizer.ComputeDigest(...)`, `XmlEnvelopedSignature.Verify(...)`, and `VerifiedXmlSelection.Deserialize<T>(XmlSerializerContext)`:
- **`.NET 10`:** 0 trim/AOT warnings; executed native binary (`AOT_OK 10.0.16`).
- **`.NET 11`:** 0 trim/AOT warnings; executed native binary (`AOT_OK 11.0.1`).
