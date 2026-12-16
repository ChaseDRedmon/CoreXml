# P16.6 Evidence Report — Authenticated XML Encryption 1.1 (`#686`)

**Issue:** `#686` (Phase 3 of `#680` / Milestone P16)
**Date:** 2026-12-16
**Host:** Linux x64 (`CachyOS`, 24 logical CPUs)
**Runtimes:** `.NET 10.0.8` & `.NET 11.0.1`
**Evidence CSVs (gitignored):** `artifacts/p16-686-xmlenc/stages-net10.csv`, `artifacts/p16-686-xmlenc/stages-net11.csv`

---

## 1. Runtime, Provider & Wire Algorithm Capability Table

`.NET`'s legacy `System.Security.Cryptography.Xml.EncryptedXml.XmlEncAES256Url` (`http://www.w3.org/2001/04/xmlenc#aes256-cbc`) denotes **unauthenticated AES-256-CBC** and does not implement XML Encryption 1.1 AES-GCM or explicit RSA-OAEP-1.1 (`SHA-256` + `MGF1-SHA256`). `System.Text.Xml.Cryptography.XmlEncryption` implements XML Encryption 1.1 natively over UTF-8 directly on `.NET`'s shared-framework `AesGcm` and `RSA` providers with **zero `System.Security.Cryptography.Xml` runtime dependency** and **100% NativeAOT compatibility**:

| Wire Algorithm URI | Enum / Profile Role | Provider Primitive | `.NET 10.0.8` Linux x64 | `.NET 11.0.1` Linux x64 | Default Profile (`Aes256GcmRsaOaepSha256V1`) |
| --- | --- | --- | --- | --- | --- |
| `http://www.w3.org/2009/xmlenc11#aes256-gcm` | `XmlContentEncryptionAlgorithm.Aes256Gcm` | `System.Security.Cryptography.AesGcm` (256-bit key, 96-bit IV, 128-bit tag) | Supported (`AesGcm.IsSupported = true`) | Supported (`AesGcm.IsSupported = true`) | **Allowed (Default)** |
| `http://www.w3.org/2009/xmlenc11#aes128-gcm` | `XmlContentEncryptionAlgorithm.Aes128Gcm` | `System.Security.Cryptography.AesGcm` (128-bit key, 96-bit IV, 128-bit tag) | Supported (`AesGcm.IsSupported = true`) | Supported (`AesGcm.IsSupported = true`) | Opt-in only (rejected by default profile) |
| `http://www.w3.org/2009/xmlenc11#rsa-oaep` + `#sha256` + `#mgf1sha256` | `XmlKeyManagementAlgorithm.RsaOaepSha256Mgf1Sha256` | `RSA.Encrypt` / `RSA.TryDecrypt(RSAEncryptionPadding.OaepSHA256)` (`>= 2048`-bit key, empty PSource) | Supported (OpenSSL 3) | Supported (OpenSSL 3) | **Allowed (Default)** |
| `http://www.w3.org/2001/04/xmlenc#aes256-cbc` / `#aes128-cbc` | Legacy CBC (`EncryptedXml.XmlEncAES256Url`) | Excluded (unauthenticated; vulnerable to padding/chosen-ciphertext oracles) | — | — | **Rejected (`UnsupportedAlgorithm`)** |
| `http://www.w3.org/2001/04/xmlenc#rsa-1_5` | Legacy PKCS#1 v1.5 key transport | Excluded (Bleichenbacher oracle surface) | — | — | **Rejected (`UnsupportedAlgorithm`)** |
| `http://www.w3.org/2001/04/xmlenc#rsa-oaep-mgf1p` / SHA-1 MGF / `OAEPparams` | Ambiguous / SHA-1 / custom-label OAEP | Excluded (`.NET RSAEncryptionPadding.OaepSHA256` fixes empty label; SHA-1 disabled) | — | — | **Rejected (`UnsupportedAlgorithm`)** |

---

## 2. Wire Specification, Modes & Largest Supported Unit

- **XML Encryption 1.1 §5.2.4 AES-GCM Wire Order:** `<xenc:CipherData><xenc:CipherValue>` contains Base64 of `IV[12 bytes] || Ciphertext[N bytes] || AuthenticationTag[16 bytes]` with zero AAD. A fresh cryptographically random CEK (`32 B` for AES-256-GCM, `16 B` for AES-128-GCM) and fresh 96-bit IV (`12 B`) are generated per operation via `RandomNumberGenerator.Fill`.
- **Recipient Key Transport (`xenc:EncryptedKey`):** Single inline `<xenc:EncryptedKey>` under `<xenc:EncryptedData>/<ds:KeyInfo>` using explicit `<xenc:EncryptionMethod Algorithm="http://www.w3.org/2009/xmlenc11#rsa-oaep">`, `<ds:DigestMethod Algorithm="http://www.w3.org/2001/04/xmlenc#sha256"/>`, and `<xenc11:MGF xmlns:xenc11="http://www.w3.org/2009/xmlenc11#" Algorithm="http://www.w3.org/2009/xmlenc11#mgf1sha256"/>`.
- **Replacement Modes & Context Handling:**
  - **`XmlEncryptionMode.Element` (`http://www.w3.org/2001/04/xmlenc#Element`):** Replaces the entire selected element (including root elements). Captures any in-scope ancestor namespace declarations not already declared on the target and injects them onto the encrypted element so the plaintext is standalone well-formed XML; prolog, comments, PIs, and outer siblings outside the selection are preserved untouched.
  - **`XmlEncryptionMode.Content` (`http://www.w3.org/2001/04/xmlenc#Content`):** Replaces only inner child elements, text, or mixed content inside the target element (expanding self-closing `<Target/>` cleanly on encrypt). Post-decryption validation wraps the authenticated plaintext in a synthetic envelope carrying the container's exact in-scope namespaces before exposing `DecryptedXmlResult`.
- **Trust Boundary:** Successful AES-GCM authentication proves only that someone holding the CEK produced the encrypted selection. Because the CEK is wrapped under the recipient's **public** RSA key, XML Encryption alone **never authenticates sender identity** and **never authenticates surrounding unencrypted XML, attributes, or prolog** (`DecryptedXmlResult.UnauthenticatedScope` states this explicitly).
- **Largest Supported Encrypted Unit:** Because AES-GCM requires authenticating the full 128-bit tag before exposing any plaintext (one-shot AEAD), the encrypted unit is explicitly bounded by `XmlSecurityLimits`:
  - Under `XmlSecurityLimits.Default` (`MaxInputBytes = 1 MiB`, `MaxDecodedBase64Bytes = 1 MiB`): maximum plaintext per encrypted unit is **~`767 KiB`** (`(767 KiB + 28 B) × 4/3 ≈ 1,023 KiB` Base64 wire + `~1 KiB` `<EncryptedData>` envelope `<= 1 MiB`).
  - With explicit `2 MiB` limits (benchmarked in `xmlenc-element-1mb` below): supports **`1.03 MiB` (`1,084,390 B`) plaintext → `1.38 MiB` (`1,448,113 B`) wire XML**. Larger payloads should be carried as external/detached encrypted attachments rather than inline Base64 XML.

---

## 3. Security Audit: XML Encryption 1.1 §§5–6, CVE-2026-50527 & CVE-2026-50648

| Threat / Advisory | Root Cause in Legacy `EncryptedXml` | Structural Mitigation in `System.Text.Xml.Cryptography.XmlEncryption` | Failure Mode / Code |
| --- | --- | --- | --- |
| **CVE-2026-50527** (`GHSA-mmjf-rqrv-855v`) | Uncontrolled recursion via deeply nested XML or `xenc:CipherReference` transform chains causing stack overflow DoS | Iterative non-recursive `Utf8XmlReader` with strict `MaxDepth`; `xenc:CipherReference` unconditionally rejected in preflight before any transform or URI resolution | `ProfileMismatch` (`STX_SEC_EXTERNAL_CIPHER_REF`) / `LimitExceeded` (`STX_SEC_LIMIT_DEPTH`) |
| **CVE-2026-50648** (`GHSA-23rf-6693-g89p`) | Unbounded memory / resource consumption via crafted encrypted XML and transform chains | Strict upfront `MaxInputBytes`, `MaxDecodedBase64Bytes`, `MaxEncryptedNodes`, `MaxDecodedCharacters`, `MaxAggregateWorkUnits`, plus post-decryption bounded preflight | `LimitExceeded` (`STX_SEC_LIMIT_*`) |
| **External / Recursive Key Discovery** | `ds:RetrievalMethod` or nested `xenc:EncryptedKey` inside `EncryptedKey/KeyInfo` triggering SSRF or key-unwrap loops | `ds:RetrievalMethod` unconditionally rejected; ancestor stack check forbids any `xenc:EncryptedKey` nested under `xenc:EncryptedKey`; local-only `IXmlDecryptionKeyResolver` | `ProfileMismatch` (`STX_SEC_EXTERNAL_KEY_REF` / `STX_SEC_RECURSIVE_ENCRYPTED_KEY`) |
| **Cryptographic / Padding / Recipient Oracles** | Distinguishable exceptions between key-not-found, RSA-OAEP failure, truncation, and AEAD tag failure | All 6 failure modes (unknown recipient, wrong RSA key, OAEP unwrap error, wrong CEK size, `< 28 B` wire truncation, invalid IV/CT/GCM tag) collapse to **one identical** exception | `AuthenticationFailed` (`STX_SEC_DECRYPTION_FAILED`, uniform safe message) |
| **Unauthenticated Plaintext Parsing** | Parsing decrypted bytes before verifying integrity | `AesGcm.Decrypt` verifies the 128-bit tag **first**; post-decryption `XmlSecurityPreflight` runs only after authentication and rejects DTDs / malformed XML / depth bombs before returning `DecryptedXmlResult` | `InvalidInput` / `LimitExceeded` (buffers zeroed on exit) |
| **Sensitive Memory Retention & Destination Mutation** | Leaving CEKs/plaintext on managed heap or partially writing output on failure | `CryptographicOperations.ZeroMemory` in `finally` on CEK, wrapped key, wire cipher, staged input, and `DecryptedXmlResult.Dispose()`; caller bytes never mutated; `Stream`/`PipeWriter` receive `0 B` on failure | Guaranteed in `finally` |

---

## 4. Benchmark Results (`.NET 10.0.8` vs `.NET 11.0.1`)

Measured with `benchmarks/System.Text.Xml.Cryptography.Benchmarks --stages-only` using thread-exact `GC.GetAllocatedBytesForCurrentThread()` (`artifacts/p16-686-xmlenc/stages-net{10,11}.csv`):

| Workload & Operation | Wire Size | `.NET 10.0.8` Mean | `.NET 10.0.8` p50 / p95 | `.NET 10.0.8` Alloc / Op | `.NET 11.0.1` Mean | `.NET 11.0.1` p50 / p95 | `.NET 11.0.1` Alloc / Op | Gen0 / 1k (`.NET 11`) | Peak Managed / RSS (`.NET 11`) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `xmlenc-element-4k` **Encrypt** | `7.50 KiB` | **`139.0 µs`** | `135.5 / 145.2 µs` | **`101.7 KiB`** | **`141.3 µs`** | `137.2 / 155.9 µs` | **`101.7 KiB`** | **`0.0`** | `14.90 MiB / 208.30 MiB` |
| `xmlenc-element-4k` **Decrypt** | `7.50 KiB` | **`642.6 µs`** | `620.5 / 771.0 µs` | **`133.5 KiB`** | **`649.6 µs`** | `607.6 / 807.8 µs` | **`133.5 KiB`** | **`0.0`** | `16.17 MiB / 209.70 MiB` |
| `xmlenc-content-4k` **Encrypt** | `7.59 KiB` | **`149.5 µs`** | `144.2 / 176.3 µs` | **`103.0 KiB`** | **`149.7 µs`** | `147.4 / 172.1 µs` | **`103.0 KiB`** | **`0.0`** | `14.99 MiB / 208.48 MiB` |
| `xmlenc-content-4k` **Decrypt** | `7.59 KiB` | **`658.8 µs`** | `627.8 / 822.3 µs` | **`135.9 KiB`** | **`666.7 µs`** | `625.6 / 813.5 µs` | **`135.9 KiB`** | **`0.0`** | `16.29 MiB / 209.81 MiB` |
| `xmlenc-element-64k` **Encrypt** | `90.20 KiB` | **`1.01 ms`** | `1.00 / 1.13 ms` | **`1.17 MiB`** | **`1.02 ms`** | `0.99 / 1.12 ms` | **`1.17 MiB`** | **`0.0`** | `40.43 MiB / 233.91 MiB` |
| `xmlenc-element-64k` **Decrypt** | `90.20 KiB` | **`1.78 ms`** | `1.72 / 2.39 ms` | **`1.63 MiB`** | **`1.62 ms`** | `1.57 / 1.85 ms` | **`1.63 MiB`** | **`0.0`** | `52.16 MiB / 237.18 MiB` |
| `xmlenc-element-1mb` **Encrypt** (`1.03 MiB` plain) | `1.38 MiB` | **`14.76 ms`** | `14.35 / 19.25 ms` | **`18.20 MiB`** | **`13.95 ms`** | `14.30 / 15.95 ms` | **`18.20 MiB`** | `200.0` | `143.45 MiB / 322.79 MiB` |
| `xmlenc-element-1mb` **Decrypt** (`1.03 MiB` plain) | `1.38 MiB` | **`18.32 ms`** | `18.00 / 22.52 ms` | **`25.29 MiB`** | **`17.22 ms`** | `16.37 / 22.87 ms` | **`25.29 MiB`** | `200.0` | `197.08 MiB / 313.11 MiB` |

**Comparison Against `#681` Cryptographic Primitives:**
- On `4 KiB` (`xmlenc-element-4k`), RSA-2048 OAEP-SHA256 unwrap alone takes **`~465 µs`** (`#681` `warm-oaep-sha256-decrypt`), representing **72%** of total `XmlEncryption.Decrypt` latency (`643–650 µs`); the remaining `~178 µs` covers full UTF-8 preflight, Base64 decoding, `AesGcm.Decrypt` (`~2.8 µs`), post-decryption XML validation, and document reconstruction with `0 Gen0` collections.
- On `4 KiB` encrypt, total latency is **`139–141 µs`** (`~20 µs` RSA-OAEP wrap + `~2.8 µs` `AesGcm.Encrypt` + `~117 µs` preflight, Base64, and XML wrapping) with `0 Gen0` collections.
- On `1.03 MiB` (`xmlenc-element-1mb`), raw `AesGcm` is `~220–257 µs` (`~4.5 GiB/s`); the dominant cost is XML preflight (`~4.92 MiB` per pass) and UTF-16 Base64 string encoding of the `1.38 MiB` `<CipherValue>`, sustaining **`~75 MiB/s` encrypt / `~60 MiB/s` decrypt** end-to-end with bounded one-shot AEAD.

---

## 5. Verification & Cross-Implementation Interop

- **Unit, Rotation, Adversarial & Interop Tests:** `System.Text.Xml.Cryptography.Tests` passes **`116/116`** tests on both `net10.0` and `net11.0` (`0` skipped, `0` warnings), including:
  - Root `#Element`, targeted child `#Element` (with inherited ancestor namespace injection), `#Content` (mixed content + self-closing elements), UTF-8/UTF-16 inputs, reflection & NativeAOT source-generated `SerializeAndEncrypt<T>` / `DeserializeDecrypted<T>`, and fresh IV/CEK uniqueness.
  - Ephemeral key rotation (`StaticRsaDecryptionKeyResolver.FromKeyRing`) across active + retiring keys and post-retirement rejection without disposing borrowed caller RSA keys.
  - Uniform `AuthenticationFailed` (`STX_SEC_DECRYPTION_FAILED`) across all 6 tampering/wrong-recipient/truncation cases.
  - Explicit rejection of AES-CBC, RSA v1.5, RSA-OAEP 1.0 SHA-1, MGF1-SHA1, `<xenc:OAEPparams>`, `<xenc:CipherReference>` (CVE-2026-50527), `<ds:RetrievalMethod>`, recursive `<xenc:EncryptedKey>`, depth/node bombs (CVE-2026-50527 / CVE-2026-50648), and post-decryption DTD/malformed XML inside valid AES-GCM ciphertext.
  - Slow-consumer `Pipe` backpressure (`pauseWriterThreshold: 1024`) and atomic `0 B` failure on non-seekable streams.
  - **Bidirectional Python `cryptography 51.0.1` + `lxml 6.2.1` Interop:** STX → Python independent decryption verifying exact XML Encryption 1.1 URIs, OAEP-SHA256/MGF1-SHA256, and `IV[12] || CT || TAG[16]`; and Python → STX decryption for both `#Element` and `#Content` fixtures.
- **NativeAOT Publish & Execution:** Verified actual `dotnet publish -p:PublishAot=true` and execution of `XmlEncryption` (`SerializeAndEncrypt<T>`, `Decrypt`, `DeserializeDecrypted<T>`, key rotation) on both `.NET 10` and `.NET 11` with `0` trim/ILC warnings.
