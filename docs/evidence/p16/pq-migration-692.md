# P16.12 Post-Quantum Migration Plan, Key Formats & .NET Provider Matrix (`#692`)

- **Milestone / Issue:** P16 (`#680` / `#692`)
- **Standards Pin (checked 2026-12-16):**
  - **FIPS 203** (ML-KEM), **FIPS 204** (ML-DSA), **NIST SP 800-227** (KEM recommendations), **NIST CSWP 39** (Cryptographic Agility)
  - **RFC 9881** (PKIX ML-DSA X.509), **RFC 9935** (PKIX ML-KEM X.509), **RFC 9794** (Hybrid Terminology)
  - **IETF Individual Internet-Draft `draft-eastlake-rfc9231bis-xmlsec-uris-11`** (published 2026-11-19; still an individual Internet-Draft — **NOT finalized RFC**)
- **Host & Runtimes Measured:** Linux x64 (24 CPUs), OpenSSL `4.1.1`, `.NET 10.0.8` & `.NET 11.0.1`, Python `3.13.14` (`cryptography 51.0.1`, `lxml 6.2.1`)
- **Policy Invariant:** All draft PQ XML URIs remain **disabled / absent from shipping defaults** (`XmlSignatureProfile.EnvelopedRsaSha256ExcC14nV1` and `XmlEncryptionProfile.Aes256GcmRsaOaepSha256V1` fail closed on draft PQ URIs).

---

## 1. Migration Order & Asset Lifetime Inventory

| Asset / Layer | Retention / Harvest-Now-Decrypt-Later Risk | Recommended PQ Priority | Classical Removal Authority |
| --- | --- | --- | --- |
| **Long-retention encrypted clinical records (C-CDA, FHIR, encrypted XML archives)** | **High** (10–30+ year HIPAA/clinical retention) | **1st — Prioritize ML-KEM** (with authenticated AES-256-GCM once wire profile converges) | Endpoint & archive policy owner |
| **Transport security (TLS 1.3 ML-KEM hybrid)** | **High** (recorded wire traffic) | **Immediate at OS/Kestrel/OpenSSL TLS layer** (independent of XML layer) | Infrastructure / endpoint owner |
| **Long-lived archived document signatures** | **Medium** (multi-year non-repudiation) | **2nd — Track ML-DSA** alongside RFC 9881 PKI & peer XMLDSig convergence | Partner trust policy & CA |
| **Short-lived SAML 2.0 / IHE XUA assertions (5–60 min TTL)** | **Low** (short validity window; replay-protected) | **3rd — Wait for SAML / IHE / TEFCA partner convergence** | Federation / QHIN trust framework |

---

## 2. Runtime, Provider, Key Format & X.509 Compatibility Matrix

Measured directly via `artifacts/p16-692-694-pq/probe` and `PostQuantumEvaluationTests` (`net10.0` & `net11.0`):

| Capability | `.NET 10.0.8` (Linux / OpenSSL 4.1.1) | `.NET 11.0.1` (Linux / OpenSSL 4.1.1) | Python `cryptography 51.0.1` | Operational & Servicing Notes |
| --- | --- | --- | --- | --- |
| **`MLDsa.IsSupported`** (`44 / 65 / 87`) | `True` (`0 B` span sign/verify) | `True` (`0 B` span sign/verify) | `True` (`MLDSA44/65/87`) | Check `MLDsa.IsSupported` at startup; fail closed (`UnsupportedProvider`) when `False` — never downgrade to RSA |
| **`MLKem.IsSupported`** (`512 / 768 / 1024`) | `True` (`0 B` span encap/decap) | `True` (`0 B` span encap/decap) | `768 / 1024` only (**`MLKEM512` absent**) | Peer matrix gap: Python `cryptography 51.0.1` intentionally omits ML-KEM-512; standardize pilot targets on **ML-KEM-768 / 1024** |
| **`SYSLIB5006` Experimental Attributes** | `MLDsa`: **18** methods; `MLKem`: **14** methods; `CertificateRequest`: **6** ctors | `MLDsa`: **4** methods; **`MLKem`: 0 methods (stabilized!)**; `CertificateRequest`: **6** ctors | N/A | Isolate any future PQ package/adapter; **zero library-wide `SYSLIB5006` suppression** in `System.Text.Xml.Cryptography` |
| **Raw Public Key & SPKI Import/Export** | Verified for all 6 sets | Verified for all 6 sets | Raw & SPKI verified (`ML-DSA 44/65/87`, `ML-KEM 768/1024`) | Fixed-size raw keys avoid ASN.1 parsing variance; SPKI requires RFC 9881/9935 OIDs |
| **X.509 Certificate Creation (`CertificateRequest`)** | `CreateSelfSigned` works; **`Create(X509Certificate2)` throws `ArgumentException` (`OID 2.16.840.1.101.3.4.3.18`)**; works with `X509SignatureGenerator.CreateForMLDsa(caKey)` | Same behavior (`X509SignatureGenerator.CreateForMLDsa` required) | Separate PKIX builder | Documented .NET gotcha: CA-signed leaf certs MUST pass `X509SignatureGenerator.CreateForMLDsa(caKey)` |
| **X.509 Chain Validation (`X509Chain`)** | `chain.Build(leafCert) == True` for ML-DSA-65 leaf (`5,447 B` DER) and ML-KEM-768 leaf (`4,678 B` DER) under ML-DSA-65 CA (`5,466 B` DER) | Same (`chainOk == True`, `GetMLDsaPublicKey()` & `GetMLKemPublicKey()` present) | OpenSSL 4.1.1 native | Confirmed end-to-end on Linux OpenSSL 4.1.1; Windows CNG / macOS Apple CryptoKit and HSM/KMS PKCS#11 providers must be verified per target OS before pilot |
| **Non-Exportable / HSM / KMS Keys** | Provider-dependent (CNG/PKCS#11 PQ module required; software OpenSSL keys used locally) | Same | Software OpenSSL only | Requires HSM firmware supporting FIPS 203/204 + PKCS#11 v3.2; do not assume software key exportability |
| **Composite / HPKE Primitives** | `CompositeMLDsa=True`, `CompositeMLKem=False`, `Hpke=False` | `CompositeMLDsa=True`, `CompositeMLKem=True`, `Hpke=True` | Separate experimental | Keep pure PQ and prospective hybrid/composite modes strictly separate (per RFC 9794); **never invent a custom hybrid combiner or treat two independent XML signatures as a standardized composite** |
| **Unsupported-Provider Behavior** | Verified fail-closed via `UnsupportedProvider` (`STX_SEC_PQ_PROVIDER_UNAVAILABLE`) | Same | N/A | Rejects immediately; zero fallback to classical algorithms |

---

## 3. Measured Wire Sizes, Timings, Allocations & SOAP Quota Impact vs. `#681`

All benchmarks run on identical `600 B` canonical `<ds:SignedInfo>` (`SHA-256: 51132f580aebd3706a871a8f8aaab456b2f9a6a5f9895a93b1da88c556eb0a0f`) and `32 B` CEK / secret sizes:

| Algorithm | Raw PubKey (B) | SPKI (B) | Sig / CT (B) | Base64 Value (chars) | `.NET 10.0.8` p50 (µs) / Alloc | `.NET 11.0.1` p50 (µs) / Alloc |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| **RSA-2048** (classical baseline) | — | 294 | 256 | 344 | Sign `443.5 µs` / `336 B`; Verify `14.9 µs` / `56 B` | Sign `452.7 µs` / `336 B`; Verify `15.4 µs` / `56 B` |
| **ECDSA P-256** (classical baseline) | — | 91 | 64 | 88 | Sign `16.6 µs` / `144 B`; Verify `47.5 µs` / `1,272 B` | Sign `17.3 µs` / `144 B`; Verify `48.6 µs` / `1,272 B` |
| **ML-DSA-44** | 1,312 | 1,334 | 2,420 | 3,228 | Sign `326.7 µs` / `0 B`; Verify `82.8 µs` / `0 B` | Sign `399.9 µs` / `0 B`; Verify `86.6 µs` / `0 B` |
| **ML-DSA-65** | 1,952 | 1,974 | 3,309 | 4,412 | Sign `560.2 µs` / `0 B`; Verify `127.1 µs` / `0 B` | Sign `569.0 µs` / `0 B`; Verify `132.3 µs` / `0 B` |
| **ML-DSA-87** | 2,592 | 2,614 | 4,627 | 6,172 | Sign `602.0 µs` / `0 B`; Verify `196.5 µs` / `0 B` | Sign `538.7 µs` / `0 B`; Verify `199.4 µs` / `0 B` |
| **RSA-2048 OAEP-SHA256** (baseline) | — | 294 | 256 | 344 | Enc `15.9 µs` / `280 B`; Dec `446.6 µs` / `0 B` | Enc `16.5 µs` / `280 B`; Dec `459.9 µs` / `0 B` |
| **ML-KEM-512** | 800 | 822 | 768 | 1,024 | Encap `11.8 µs` / `0 B`; Decap `17.4 µs` / `0 B` | Encap `12.0 µs` / `0 B`; Decap `17.8 µs` / `0 B` |
| **ML-KEM-768** | 1,184 | 1,206 | 1,088 | 1,452 | Encap `15.7 µs` / `0 B`; Decap **`23.9 µs` / `0 B`** | Encap `15.9 µs` / `0 B`; Decap **`24.3 µs` / `0 B`** |
| **ML-KEM-1024** | 1,568 | 1,590 | 1,568 | 2,092 | Encap `20.4 µs` / `0 B`; Decap `30.9 µs` / `0 B` | Encap `21.0 µs` / `0 B`; Decap `31.6 µs` / `0 B` |

### SOAP Envelope & Quota Impact Analysis (vs. `#681` `7,055 B` Classical XUA/WS-Security Envelope)
- **Certificate growth vs. signature growth (separated):**
  - Classical RSA-2048 `<ds:SignatureValue>` (`344 B`) + 1 embedded leaf cert (`~1,061 B` Base64) = **`~1,405 B`**.
  - **ML-DSA-65** `<ds:SignatureValue>` (`4,412 B`, **+4,068 B**) + 1 embedded ML-DSA-65 leaf cert (`5,447 B` DER = `7,264 B` Base64, **+6,203 B**) = **`11,676 B`** (`+10,271 B` per signed header!).
  - Including a 2-cert ML-DSA-65 chain (`CA + leaf = 10,913 B` DER = `14,552 B` Base64) pushes a `7 KiB` SOAP envelope to **`~24.5 KiB`** (`~3.5×` classical wire size).
  - **ML-KEM-768** `<xenc:CipherValue>` adds only **`+1,108 B`** (`1,452` vs `344` chars), and an embedded ML-KEM-768 leaf cert (`4,678 B` DER = `6,240 B` Base64) adds `+5.2 KiB` if sent inline (avoidable by referencing `KeyName` / `KeyIdentifier`!).
- **Quota & Constrained Deployment Guidance:**
  - `XmlSecurityLimits.Default` (`MaxInputBytes = 1 MiB`, `MaxDecodedBase64Bytes = 256 KiB`) already accommodates ML-DSA-65 / ML-KEM-768 without silently raising global limits.
  - **Do NOT silently raise general quotas** for classical endpoints; if constrained gateways cap SOAP `<s:Header>` at `8–16 KiB` or HTTP reverse proxies cap headers, prefer out-of-band `KeyName`/SKI lookup rather than embedding full ML-DSA certificate chains in every SOAP message.

---

## 4. Rollout, Key Rollover, Archived Verification & Emergency Rollback Plan

1. **Administrative Policy Modes (Per Endpoint / Partner):**
   - `ClassicalOnly` (current production default: RSA-SHA256+ / RSA-OAEP-SHA256 + AES-256-GCM).
   - `ExperimentalPqOptIn` (future pilot only, disabled by default, requires explicit partner metadata & `PQ` profile allowlist; rejects classical downgrade!).
   - `TransitionDualAccept` (explicitly versioned rollover window during key migration, with per-sender key-ID binding — never implicit fallback on peer error or missing provider).
2. **Key Rollover & Archived Signature Verification:**
   - Retain retired public verification keys in read-only archival trust stores keyed by `(KeyId, NotBeforeUtc, NotAfterUtc)` so historical signed documents remain verifiable without granting signing rights to retired keys.
   - Maintain multi-key `IXmlDecryptionKeyResolver` rings so previously encrypted archives decrypt cleanly after recipient ML-KEM key rotation.
3. **Emergency Disablement & Rollback:**
   - Feature-flag / policy-config switch reverts outbound signing/encryption to `ClassicalOnly` immediately while keeping dual-key decryption/verification active for in-flight messages.
4. **Release Gate Prerequisite:** No PQ profile may be enabled in production defaults until (a) the IETF XML security URI draft stabilizes, (b) at least one named external peer stack (`Santuario`, `xmlsec`, `signxml`, or partner gateway) ships interoperable support, and (c) the candidate passes full `#691` qualification and independent security review.
