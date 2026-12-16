# P16.13 Investigation & Decision: Pure ML-DSA Signatures over Canonical XMLDSig `SignedInfo` (`#693`)

- **Milestone / Issue:** P16 (`#680` / `#693`)
- **Pinned Draft Revision:** `draft-eastlake-rfc9231bis-xmlsec-uris-11` §§3.3.15 & 3.3.17 (published 2026-11-19; individual Internet-Draft — **NOT finalized RFC**)
- **Normative Primitives:** FIPS 204 (`ML-DSA-44`, `ML-DSA-65`, `ML-DSA-87`), RFC 9881 (PKIX X.509 encoding)
- **Independent Peer:** Python `3.13.14` (`cryptography 51.0.1` `MLDSA44`/`MLDSA65`/`MLDSA87` + `lxml 6.2.1` Exc-C14N) alongside `.NET 10.0.8` & `.NET 11.0.1` (`System.Security.Cryptography.MLDsa` + `Utf8Canonicalizer`). *(Note: both `.NET` on Linux and Python `cryptography` bind OpenSSL `4.1.1`; no independent full XMLDSig validator such as Apache Santuario, xmlsec, or SignXML currently implements `draft-eastlake-rfc9231bis-xmlsec-uris-11` ML-DSA.)*
- **Decision:** **DEFER / RESEARCH-ONLY** — keep all draft ML-DSA URIs **disabled and excluded from shipping defaults** until `draft-eastlake-rfc9231bis-xmlsec-uris` stabilizes and an independent XMLDSig peer stack implements it.

---

## 1. Pinned Wire Contract & Pure-Mode Semantics

| Parameter | Pinned Research Value | Security / Validation Requirement |
| --- | --- | --- |
| **Draft URIs** | `http://www.w3.org/2026/08/xmldsig-more#ml-dsa-44`, `#ml-dsa-65`, `#ml-dsa-87` | Pinned to draft `-11` ONLY in test-only research harness (`PostQuantumEvaluationTests`); rejected by shipping `XmlSignatureProfile` defaults |
| **Signature Input** | **Pure ML-DSA** over exact Exc-C14N `<ds:SignedInfo>` UTF-8 bytes | Referenced payloads are still hashed by `<ds:DigestMethod>` (`sha256`/`384`/`512`); `<ds:SignedInfo>` itself is passed **unhashed** to `MLDsa.SignData` / `VerifyData`. Pre-hashing or HashML-DSA changes the algorithm and is rejected |
| **Context Semantics** | Empty context `ReadOnlySpan<byte>.Empty` by default (`<= 255 B` FIPS 204 limit) | Any non-empty context MUST be agreed explicitly out-of-band / by profile; ambiguous or mismatched context fails verification deterministically |
| **Public Key Encoding** | Raw FIPS 204 public key (`1312 / 1952 / 2592 B`) or RFC 9881 SPKI (`1334 / 1974 / 2614 B`) / X.509 cert (`5,447 B` DER for ML-DSA-65) | Reject key-parameter / URI mismatches (e.g., ML-DSA-44 key against `#ml-dsa-65` URI) and wrong signature lengths (`2420 / 3309 / 4627 B`) |
| **BCL `SignedXml` Boundary** | `SignedXml.SigningKey` is typed `AsymmetricAlgorithm` — **cannot accept `MLDsa`** | Avoid process-wide `CryptoConfig` registration; any future opt-in path must build directly on `Utf8Canonicalizer` (`#684`) and `XmlSecurityPreflight` (`#682`) without relaxing reference or target binding |

---

## 2. Reproducible Bidirectional Verification & Negative Controls (`PostQuantumEvaluationTests`)

1. **Exact 600-Byte Canonical `<ds:SignedInfo>` Reproduction:**
   - Input: `<Probe Id="T">synthetic</Probe>` → `Utf8Canonicalizer.ComputeDigest(Exc-C14N, SHA-256)` = `2PMVioELsd68nbQ4z/4kB87Rz4VerEbz6Zq/DSS24DU=`.
   - Canonical `<ds:SignedInfo>` length: **`600` UTF-8 bytes**, SHA-256: **`51132f580aebd3706a871a8f8aaab456b2f9a6a5f9895a93b1da88c556eb0a0f`** (identical across `Utf8Canonicalizer`, `.NET 10.0.8`, `.NET 11.0.1`, and `lxml 6.2.1`).
2. **Bidirectional Full Enveloped XMLDSig Interop (`ML-DSA-44`, `ML-DSA-65`, `ML-DSA-87`):**
   - **`.NET` → Python:** `.NET` signs full enveloped XML via `Utf8Canonicalizer` + `MLDsa.SignData`; Python `lxml` + `cryptography 51.0.1` verifies pure ML-DSA over canonical `SignedInfo` and confirms stripped-target SHA-256 digest and exact consumed text (`synthetic`).
   - **Python → `.NET`:** Python signs full enveloped XML via `lxml` + `cryptography 51.0.1`; `.NET` verifies via `Utf8Canonicalizer` + `MLDsa.VerifyData`.
3. **Negative Controls Verified Across All 3 Parameter Sets:**
   - **Pre-hash control:** Verifying the pure ML-DSA signature over `SHA-256(SignedInfo)` fails (`False`).
   - **Payload content tamper (`synthetic` → `changed`):** Rejected in both `.NET` and Python.
   - **Namespace tamper (`xmlns="urn:evil"` added to target):** Rejected by Exc-C14N reference digest check.
   - **Context mismatch:** Signature with context `"stx-xml-pq-ctx"` verifies with identical context and fails with empty or `"wrong-ctx"`.
   - **Downgrade & missing signature:** Replacing `#ml-dsa-*` with `#rsa-sha256` or stripping `<ds:Signature>` fails closed.
   - **Key/URI parameter mismatch:** Presenting an `ML-DSA-44` key against an `#ml-dsa-65` signature fails closed.

---

## 3. Performance, Buffering & Wire-Size Comparison vs. Classical Baselines

| Metric (`.NET 11.0.1`, `600 B` `SignedInfo`) | RSA-2048 (`#683`/`#684`) | ECDSA P-256 | ML-DSA-44 | ML-DSA-65 | ML-DSA-87 |
| --- | ---: | ---: | ---: | ---: | ---: |
| **Sign p50 / Alloc** | `452.7 µs` / `336 B` | `17.3 µs` / `144 B` | `399.9 µs` / **`0 B`** | `569.0 µs` / **`0 B`** | `538.7 µs` / **`0 B`** |
| **Verify p50 / Alloc** | **`15.4 µs`** / `56 B` | `48.6 µs` / `1,272 B` | `86.6 µs` / **`0 B`** | `132.3 µs` / **`0 B`** | `199.4 µs` / **`0 B`** |
| **Canonical `SignedInfo` Buffer** | `600 B` (bounded `<= MaxInputBytes`) | `600 B` | `600 B` | `600 B` | `600 B` |
| **Signature Growth (`<SignatureValue>` Base64)** | `344 B` (`1.0×`) | `88 B` (`0.26×`) | `3,228 B` (`9.4×`) | `4,412 B` (`12.8×`) | `6,172 B` (`17.9×`) |
| **Certificate Growth (1 Leaf Cert Base64)** | `~1,061 B` (`1.0×`) | `~550 B` | `~5,200 B` | **`7,264 B`** (`~6.8×`) | `~9,700 B` |

- **Buffering Impact:** Because `<ds:SignedInfo>` is typically `600 B – 4 KiB` even for multi-reference SOAP envelopes (references contain only 32-byte digests), passing unhashed canonical `<ds:SignedInfo>` directly to pure `MLDsa` adds **zero** large-payload buffering overhead (the 16 MiB payload still streams 1-pass through `Utf8Canonicalizer.ComputeDigest` into `IncrementalHash`).

---

## 4. Decision: **DEFER / RESEARCH-ONLY**

- **Blocking Gaps:**
  1. `draft-eastlake-rfc9231bis-xmlsec-uris-11` is still an individual Internet-Draft (URIs and any XML-level FIPS 204 context attribute remain subject to revision).
  2. No independent full XMLDSig implementation (`Apache Santuario`, `xmlsec`, `signxml`) currently implements ML-DSA XMLDSig verification; current interop validates primitive + canonical-byte agreement across bindings that share OpenSSL `4.1.1`.
  3. Shipping `System.Text.Xml.Cryptography` defaults remain classical RSA-SHA256+ with draft PQ URIs permanently disabled until standards and peer stacks converge.
