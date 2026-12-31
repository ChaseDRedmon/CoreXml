# XML Cryptography & Message Security Guide

`CoreXml` ships XML security in optional companion packages so core XML serialization stays dependency-free and SOAP/CoreWCF security stays strictly opt-in:

| Package | Runtime Dependencies | NativeAOT / Trim Status | Use For |
| --- | --- | --- | --- |
| **`CoreXml.Cryptography`** | `CoreXml` and `CoreXml.XPath` (**zero** `System.Security.Cryptography.Xml`, CoreWCF, or IdentityModel dependencies) | Verified `PublishAot=true` (`0` trim/ILC warnings) with source-generated `XmlSerializerContext` on tested contracts (`net10.0`, `net11.0`). | Streaming UTF-8 Exc-C14N 1.0 / Inclusive C14N 1.0 & C14N 1.1 (`Utf8Canonicalizer`), bounded preflight (`XmlSecurityPreflight`), URI-keyed algorithm provider extensibility (`XmlCryptoProviderSet`), enveloped/enveloping/detached/multi-reference XMLDSig (`XmlEnvelopedSignature`, `XmlStreamingSignature`), W3C XPath Filter 2.0, `ds:KeyInfo` matching (`XmlKeyInfoMatcher` including `dsig11:DEREncodedKeyValue`), and XML Encryption 1.1 AES-GCM + RSA-OAEP-SHA256 / ECDH-ES (`HKDF-SHA256/384/512`) including detached binary AEAD/`CipherReference` (`XmlEncryption`). |
| **`CoreXml.Cryptography.Legacy`** | `CoreXml.Cryptography` (**zero** `System.Security.Cryptography.Xml`, CoreWCF, or global static registry) | Verified `PublishAot=true` (`0` trim/ILC warnings). | Quarantined, explicitly opt-in legacy interoperability (`RSA-SHA1`, `SHA-1`, `AES-256/128-CBC` ISO 10126, `RSA-1.5`, `RSA-OAEP-MGF1P`, Carequality/TEFCA presets) and pre-mirrored Stage-2 classical providers (`RSA-2048`, `P-256`, `AES-128-GCM`). Flagged by `CXML9004`, `CXML9006`, `CXML9007`, and `CXML9009` (outside `Legacy`). |
| **`CoreXml.Cryptography.XAdES`** | `CoreXml`, `CoreXml.Cryptography` | Verified `PublishAot=true` (`0` trim/ILC warnings). | Offline-first ETSI EN 319 132-1 XAdES Baseline profiles (`B-B`, `B-T`, `B-LT`, `B-LTA`) across enveloped, detached, and enveloping modes, including strict classical presets. |
| **`CoreXml.Saml2`** | `CoreXml`, `CoreXml.Cryptography` | Verified `PublishAot=true` (`0` trim/ILC warnings). | Standalone NativeAOT SAML 2.0 assertions, AuthnRequest/Response, HTTP-Redirect binding, and metadata profiles (`Saml2SignatureProfiles`, `Saml2EncryptionProfiles`). |
| **`CoreXml.As4`** | `CoreXml`, `CoreXml.Cryptography` | Verified `PublishAot=true` (`0` trim/ILC warnings). | EU eDelivery AS4 1.15 and 2.0 (ebMS 3.0) message protection and validation profiles with permanent legacy URI bans. |
| **`CoreXml.CoreWCF.Security`** | `CoreXml`, `CoreXml.Cryptography`, `CoreXml.CoreWCF`, `Microsoft.IdentityModel.Tokens.Saml`, `Microsoft.Bcl.Cryptography` | **Not NativeAOT-compatible** (CoreWCF & IdentityModel rely on dynamic/reflection dispatch). Supported on framework-dependent and self-contained CoreCLR (`net10.0`, `net11.0`). | Pre-dispatch ASP.NET Core middleware for IHE XUA SAML 2.0 (`XuaSoapSecurityMiddleware`), WS-Security 1.1.1 SOAP 1.1/1.2 signatures & encryption (`WsSecuritySoapMiddleware`), WS-Trust 1.3/1.4 (`WsTrustSerializer`), and SwA 1.1.1 / MTOM-XOP attachment security (`SoapAttachmentMiddleware`). |

---

## Supported Security Profiles & Explicit Non-Goals

- **Canonicalization:** Exclusive XML C14N 1.0 (with and without comments, plus `InclusiveNamespaces PrefixList`), Inclusive C14N 1.0 (with and without comments), and **Canonical XML 1.1** (with and without comments).
- **XMLDSig 1.1:** RSA-SHA256/384/512, RSASSA-PSS-SHA256/384/512, and ECDSA-SHA256/384/512 (IEEE P1363 fixed concatenation); SHA-256/384/512 digests; enveloped, enveloping (`<ds:Object>` XML & Base64), detached (binary, Base64, canonicalized XML), and bounded multi-reference layouts; **W3C XPath Filter 2.0** (`XmlDsigXPathFilter2Transform`); and bounded constant-time `ds:KeyInfo` parsing/matching via `XmlKeyInfoMatcher` (`ds:X509Certificate`, `ds:X509SKI`, `ds:RSAKeyValue`, `dsig11:ECKeyValue`, and `dsig11:DEREncodedKeyValue` SPKI; rejects `ds:RetrievalMethod` and conflicting key bindings fail-closed). Legacy SHA-1, MD5, legacy XMLDSig XPath 1.0 transform (`REC-xpath-19991116`), XSLT, external `http://`/`file://` URIs, DTDs, and entity expansion are **permanently rejected in core**.
- **XML Encryption 1.1:** Authenticated `AES-256-GCM` / `AES-128-GCM` (`#Element`, `#Content`, and detached binary AEAD / `<xenc:CipherReference>`) with `RSA-OAEP` (`SHA-256` + `MGF1-SHA256`) and `ECDH-ES` (`HKDF-SHA256/384/512` + `AES-128-KW`/`AES-256-KW`) gated by explicit `XmlKeyConstraintPolicy` EC curve floors (`AllowedEcCurves` / `MinimumEcCurveBits`). Legacy `AES-CBC` and `RSAES-PKCS1-v1_5` are **permanently rejected in core**. Encryption alone provides confidentiality and ciphertext integrity — pair with XMLDSig (`SignThenEncrypt`) when sender authenticity is required.
- **URI-Keyed Provider Architecture (Zero Global Registry):** `XmlSignatureProfile` and `XmlEncryptionProfile` carry immutable per-profile `XmlCryptoProviderSet` collections implementing `IXmlSignatureAlgorithmProvider`, `IXmlDigestAlgorithmProvider`, `IXmlKeyManagementProvider`, `IXmlContentEncryptionProvider`, and `IXmlKeyInfoParser`, plus separate outbound default algorithm URIs vs. inbound allowed URI sets for zero-downtime migration windows. Unregistered URIs fail closed with `XmlSecurityFailureKind.UnsupportedAlgorithm`. Verified and decrypted outputs expose `AlgorithmUri` and `XmlAlgorithmSecurityTier` telemetry (`PostQuantum`, `Hybrid`, `ClassicalStrong`, `LegacyCompat`).
- **Strict Classical Presets & Analyzers:** Across `Cryptography`, `Legacy`, `XAdES`, `Packaging.Asic`, `Saml2`, `As4`, `Iso20022`, `CoreWCF.Security`, `Epub`, and `Media.Imf`, strict classical presets enforce `RSA >= 3072` (`RSA-PSS` preferred), `ECDSA` / `ECDH-ES` `P-384`/`P-521` (rejecting `P-256`), `SHA-384`/`SHA-512` digests, `HKDF-SHA384`/`512`, and `AES-256-GCM` (rejecting `AES-128-GCM`). Note that `RSA-3072` and `P-384` are interim classical hardening per NIST IR 8547 (deprecated after 2030, disallowed after 2035) and CNSA 2.0. Roslyn analyzers `CXML9001–CXML9009` govern all 10 cryptography-consuming packages: deprecated core presets (`CXML9001` with primary upgrade + optional `LegacyMirror` CodeFix), `RSA < 3072` / `P-256` floors (`CXML9002`), metadata-driven deprecated algorithm enums (`CXML9003`), `Legacy` / `Evicted` dependencies (`CXML9004`), `RSASSA-PKCS1-v1_5` upgrade guidance (`CXML9005`), unauthenticated legacy AES-CBC guards (`CXML9006`), deprecated APIs inside `Legacy` (`CXML9007` with CodeFix), opt-in post-quantum preset hints (`CXML9008`, disabled by default), and evicted legacy URI quarantine enforcement outside `Legacy` (`CXML9009`).
- **Ed25519 / X25519 Zero-External-Dependency Decision:** Neither `.NET 10.0.16` nor `.NET 11.0.1` ships standalone `Ed25519` or `X25519` types (`dotnet/runtime#63174`, `dotnet/runtime#126206`; only `CompositeMLDsaAlgorithm` mentions `Ed25519`). To preserve zero external cryptographic dependencies, `XmlCryptoProviderCapabilities.IsSupported(...)` returns `false` and both algorithms fail closed with `XmlSecurityFailureKind.UnsupportedProvider` by default. Callers needing Curve25519 plug in an external backend explicitly via `IXmlCustomSignatureProvider` (enforcing exact 64-byte Ed25519 signatures) or `IXmlKeyAgreementProvider` (feeding raw 32-byte shared secrets into `HKDF` -> `AesKeyWrap` -> `AesGcm`).
- **SOAP / Healthcare Middleware (`CoreXml.CoreWCF.Security`):** Runs **before `UseServiceModel()`** so untrusted, replayed, oversized, or tampered envelopes are rejected with a privacy-safe SOAP Fault before CoreWCF dispatch. `XuaSamlValidationOptions.SignatureProfile` and `SenderVouchesKeyConstraints` are configurable for strict classical, custom provider, or explicitly attached compatibility profiles.
- **`0.4.0` PKI Trust, Unified Replay Protection, Telemetry & SC-4 Controls:**
  - **PKI chain trust (`X509ChainTrustPolicy` / `X509ChainTrustPolicyOptions`):** Fail-closed `CustomRootTrust` by default, anti-SSRF local anchor gating before online CRL/OCSP fetches, `DisableCertificateDownloads = true`, strict offline DER CRL validation (`X509OfflineCrlValidator` with multi-CRL revocation scanning and inner/outer `AlgorithmIdentifier` DER equality), intermediate CA RSA >= 2048 / NIST curve checks, EKU/KeyUsage/Subject/DNS/URI SAN checks, `TimeProvider` + `ClockSkew`, and bounded leaf-cache eviction.
  - **Unified async replay protection (`IXmlAsyncReplayCache` / `BoundedXmlReplayCache`):** SHA-256 hashed replay keys with non-blocking async paths across `CoreXml.Cryptography`, `CoreXml.Saml2` (`Saml2FailureKind.ReplayDetected`, `MaxAssertionLifetime`, `ReplayCache`), `CoreXml.As4` (fail-closed default `BoundedAs4ReplayCache` + `AsyncAs4ReplayCacheAdapter`), and `CoreXml.CoreWCF.Security` (`AsyncXmlReplayCacheAdapter`).
  - **Privacy-safe security audit callbacks & telemetry:** Non-PHI `XmlSecurityAuditEvent` / `XmlSecurityTelemetry` (`ActivitySource`/`Meter` `"CoreXml.Security"`), enriched `SoapSecurityAuditEvent` + `SoapSecurityTelemetry`, and `FhirDirectoryAuditEvent` / `FhirDirectoryTelemetry` (`"CoreXml.Json.AspNetCore"`).
  - **Memory & spill scrubbing:** `ZeroingArrayPool` (`CryptographicOperations.ZeroMemory` before `ArrayPool<byte>.Return` / `ArrayPool<char>.Return`, covering oversized buffers), public `XmlZeroingMemoryPool.Shared`, ephemeral AES-256-GCM encrypted disk spills (`XmlEncryptedTempFile`) for MTOM/AS4/SOAP attachments, and `CXML9001` warnings on omitted/`null` Stage-2 defaults with `XmlCryptographyFixAllProvider` multi-URI `FixAll` support. See [Regulated Healthcare & Enterprise Hardening](REGULATED-HARDENING.md).
- **`0.2.0` Quota & Verified-Header Controls:** Security options and limits add `MaxCandidateVerificationAttempts` (`CoreXml.Cryptography`, `XAdES`, `Saml2`, `As4`), `MaxCertificatesPerEntity` (`Saml2`), `MaxUnsignedProperties` and `VerifiedTargetXmlUtf8` (`XAdES`), and `StripVerifiedSecurityHeader` (default `true` on `XuaSamlValidationOptions`, `WsSecuritySoapValidationOptions`, and `SoapAttachmentValidationOptions`). All shipped security assemblies are strong-name signed (`PublicKeyToken=cb1b1974a756f606`) with zero `unsafe` blocks and default `CryptographicOperations.ZeroMemory` buffer zeroing.
- **XAdES, SAML 2.0, and AS4:** Offline-first ETSI EN 319 132-1 XAdES (`B-B`/`B-T`/`B-LT`/`B-LTA`), standalone NativeAOT SAML 2.0, and EU eDelivery AS4 1.15/2.0 profiles ship with strict classical presets alongside Stage-2 compatibility presets.

---

## Post-Quantum XML Security (`ML-DSA` & `ML-KEM`, `[Experimental("CXMLPQC001")]`)

`CoreXml.Cryptography` includes native post-quantum XMLDSig (`ML-DSA-44/65/87`, FIPS 204) and XML Encryption (`ML-KEM-512/768/1024`, FIPS 203, paired with `HKDF-SHA384`/`SHA-512`, RFC 3394 `AES-256-KW`, and `AES-256-GCM`) built directly on .NET 10 / .NET 11 BCL `System.Security.Cryptography.MLDsa` and `MLKem` — **zero** third-party native cryptographic libraries.

### Platform Requirements & Fail-Closed Behavior
- **Linux:** Requires host **OpenSSL 3.5+** (verified on OpenSSL 4.1.1 with .NET `10.0.16` and `11.0.1`).
- **Windows:** Requires Windows 11 / Windows Server CNG builds with ML-DSA/ML-KEM support.
- **Capability probes & fail-closed guarantees:** Call `XmlCryptoProviderCapabilities.IsMlDsaSupported` / `IsMlKemSupported` (or `EnsureMlDsaSupported()` / `EnsureMlKemSupported()`). On unsupported OSes or runtimes, signing, verification, encryption, and decryption fail closed with `XmlSecurityFailureKind.UnsupportedProvider` rather than downgrading to classical algorithms.
- **TFM routing:** .NET 10 `SYSLIB5006` X.509/SPKI interop calls are isolated inside `PqBclInterop.net10.cs` / `PqBclInterop.net11.cs` (zero `#if NET*` sprawl).

### Wire Layout & Presets
- **URI namespace (`draft-eastlake-rfc9231bis`):** Both signatures and KEM algorithms use `http://www.w3.org/2026/08/xmldsig-more#` (`#ml-dsa-44`, `#ml-dsa-65`, `#ml-dsa-87`, `#ml-kem-512`, `#ml-kem-768`, `#ml-kem-1024`).
- **Signature context:** Optional `<dsig-more:SignatureContext>` (`xs:base64Binary`, `0..255` bytes per FIPS 204) is emitted inside `<SignatureMethod>` only when non-empty and rejected fail-closed for classical/non-parameterized algorithms or lengths `> 255` bytes.
- **KeyInfo SPKI:** `XmlKeyInfoMatcher` parses and validates `dsig11:DEREncodedKeyValue` SPKIs for all 6 FIPS 203/204 OIDs (`2.16.840.1.101.3.4.3.17–19`, `2.16.840.1.101.3.4.4.1–3`), enforcing absent `AlgorithmIdentifier` parameters, `0` unused bits, exact raw key byte lengths (`1312`/`1952`/`2592` for ML-DSA; `800`/`1184`/`1568` for ML-KEM), and `ImportSubjectPublicKeyInfo` validation when supported on the host.
- **High-level presets:** `Cnsa20V1` (`ML-DSA-87`, `ML-KEM-1024`, `SHA-384/512`, `AES-256-GCM`) and `PostQuantumV1` (`ML-DSA-65/87`, `ML-KEM-768/1024`, `SHA-384/512`, `AES-256-GCM`) are available across `CoreXml.Cryptography`, `CoreXml.Saml2`, `CoreXml.CoreWCF.Security`, `CoreXml.Cryptography.XAdES`, and `CoreXml.As4`; directional `TransitionPostQuantumStrictClassical` presets (outbound PQ, inbound PQ or strict classical `RSA >= 3072` / `P-384+`) are included on `XmlSignatureProfile`, `XmlEncryptionProfile`, `Saml2SignatureProfiles`, and `As4SecurityProfile`.
- **Telemetry:** `ML-DSA` and `ML-KEM + AES-256-GCM` verified/decrypted results report `XmlAlgorithmSecurityTier.PostQuantum` (paired `AES-128-GCM` or weaker ciphers preserve weakest-link `LegacyCompat`).

### `[Experimental("CXMLPQC001")]` Graduation Gate & `CompositeMLDsa` Evaluation
- **Graduation gate:** All PQ wire APIs and presets carry `[Experimental("CXMLPQC001")]` until (1) `draft-eastlake-rfc9231bis` reaches final RFC status and (2) golden cross-implementation interoperability vectors pass against `xmlsec1` and/or Apache Santuario (note: `xmlsec1` is not installed on the current verification host; FIPS 203/204 deterministic seed consistency tests and BCL roundtrips are verified).
- **Hybrid / `CompositeMLDsa` evaluation:** Pure `ML-DSA`/`ML-KEM` plus directional transition presets (`TransitionPostQuantumStrictClassicalV1`) ship first aligned with `draft-eastlake-rfc9231bis` and CNSA 2.0. Future composite/hybrid XML URIs (using BCL `CompositeMLDsa` where available) can plug straight into the URI-keyed `IXmlSignatureAlgorithmProvider` seam via `*.net10.cs` / `*.net11.cs` file routing without `#if NET*` sprawl.

### Measured PQ vs. Strict-Classical Micro-Benchmarks
Measured on Linux x64 (Ryzen 9 5900X, OpenSSL 4.1.1, Release, 10 warmup + 50 timed iterations, median latency and managed allocations per op on a small clinical XML envelope with `#Element` encryption):

| Operation | `.NET 10.0.16` Median (µs) | `.NET 10.0.16` Alloc (B) | `.NET 11.0.1` Median (µs) | `.NET 11.0.1` Alloc (B) |
| --- | ---: | ---: | ---: | ---: |
| Sign `RSA-PSS-3072/SHA-384` | `1,492.3` | `12,352` | `1,475.4` | `12,336` |
| Verify `RSA-PSS-3072/SHA-384` | `252.9` | `7,792` | `199.5` | `7,760` |
| Sign `ECDSA-P384/SHA-384` | `356.6` | `10,376` | `462.2` | `10,312` |
| Verify `ECDSA-P384/SHA-384` | `576.9` | `5,056` | `588.5` | `5,024` |
| Sign **`ML-DSA-65/SHA-384`** | **`924.7`** | `34,616` | **`679.7`** | `34,616` |
| Verify **`ML-DSA-65/SHA-384`** | **`457.3`** | `29,512` | **`317.3`** | `29,016` |
| Sign **`ML-DSA-87/SHA-384`** | **`825.9`** | `44,680` | **`797.8`** | `44,680` |
| Verify **`ML-DSA-87/SHA-384`** | **`588.2`** | `38,464` | **`415.6`** | `37,968` |
| Encrypt `RSA-OAEP-3072 + AES-256-GCM` | `144.6` | `13,216` | `149.0` | `13,216` |
| Decrypt `RSA-OAEP-3072 + AES-256-GCM` | `1,445.7` | `3,496` | `1,462.3` | `3,504` |
| Encrypt `ECDH-ES-P384/HKDF-SHA384 + AES-256-GCM` | `824.5` | `12,928` | `750.1` | `11,256` |
| Decrypt `ECDH-ES-P384/HKDF-SHA384 + AES-256-GCM` | `591.5` | `5,608` | `593.5` | `3,960` |
| Encrypt **`ML-KEM-768/HKDF-SHA384 + AES-256-GCM`** | **`128.5`** | `14,064` | **`113.4`** | `12,640` |
| Decrypt **`ML-KEM-768/HKDF-SHA384 + AES-256-GCM`** | **`139.6`** | `5,464` | **`111.1`** | `4,040` |
| Encrypt **`ML-KEM-1024/HKDF-SHA384 + AES-256-GCM`** | **`133.8`** | `15,832` | **`118.8`** | `14,408` |
| Decrypt **`ML-KEM-1024/HKDF-SHA384 + AES-256-GCM`** | **`151.0`** | `5,968` | **`119.5`** | `4,544` |

---

## Rolling Deprecation Architecture & Post-Quantum Trajectory

To transition from classical asymmetric cryptography to a post-quantum-only core without rewriting the XMLDSig / XML Encryption engine, algorithms follow a 5-stage per-profile lifecycle across all 10 cryptography-consuming packages (`Cryptography`, `Legacy`, `XAdES`, `Asic`, `Saml2`, `As4`, `Iso20022`, `CoreWCF.Security`, `Epub`, and `Media.Imf`):

| Stage | Where It Lives | Core Behavior | Compiler / Analyzer Signal |
| --- | --- | --- | --- |
| **0. Preview** | Core (`[Experimental("CXMLPQC001")]`) | Opt-in while RFC / interop stabilizes | Experimental opt-in warning |
| **1. Active** | **Core** | Built-in provider + recommended presets | Clean (`0` warnings); optional `CXML9008` PQ/transition hint when enabled |
| **2. Deprecated** | **Core** *and* mirrored in **`Legacy`** | Removed from default presets; tagged via `[XmlAlgorithmLifecycle]` | `CXML9001`–`CXML9003` warning w/ CodeFix (plus optional `LegacyMirror` fix when `Legacy` is referenced) |
| **3. Evicted** *(next major)* | **`Legacy` only** | Core rejects URI fail-closed (`UnsupportedAlgorithm`) unless caller explicitly attaches a `Legacy` provider to that profile | `CXML9004` (`Info`) on `Evicted` / `Legacy` usage; `CXML9006` on unguarded legacy AES-CBC; `CXML9009` (`Warning`) on evicted URIs passed outside `Legacy` |
| **4. Deprecated in Legacy** | **`Legacy` only** (removal scheduled) | Marked `[XmlAlgorithmLifecycle(Deprecated, ...)]` inside `CoreXml.Cryptography.Legacy` or on an `Evicted` type | `CXML9007` (`Warning`) w/ CodeFix |

Major-version trajectory aligned with NIST IR 8547 and CNSA 2.0:
- **`1.0` (2026–2027):** Algorithm-agnostic URI provider engine. Active classical baseline: `RSA >= 3072` (`RSA-PSS` preferred), `ECDSA` / `ECDH-ES` `P-384`/`P-521`, `SHA-384`/`SHA-512` (+ `SHA-256`), `AES-256-GCM`. `RSA-2048`, `P-256`, and `AES-128-GCM` enter Stage 2 (`CXML9001–CXML9003`). `ML-DSA` and `ML-KEM` build on `.NET 10`/`.NET 11` BCL `System.Security.Cryptography` as opt-in preview extensions, and legacy interop (`RSA-SHA1`, `SHA-1`, `AES-CBC` ISO 10126, `RSA-1.5`, `RSA-OAEP-MGF1P`) isolates cleanly in `CoreXml.Cryptography.Legacy`.
- **`2.0` (~2028–2030):** `ML-DSA` + `ML-KEM` (and hybrid) become default presets. `RSA-2048`, `P-256`, `AES-128-GCM`, and `RSA-PKCS1-v1_5` signatures move to Stage 3 (`Legacy` only). Remaining classical asymmetric (`RSA-3072/4096`, `P-384/P-521`, `Ed25519`/`X25519`) moves to Stage 2 + mirrored in `Legacy` 2.x.
- **`3.0` (~2030–2035):** Remaining classical asymmetric algorithms move to Stage 3 (`Legacy` only). Core ships exclusively post-quantum asymmetric (`ML-DSA`, `ML-KEM`, `SLH-DSA`) plus quantum-safe symmetric/hashes (`AES-256-GCM`, `SHA-384`/`SHA-512` / `SHA-3`).

Non-negotiable invariants: per-profile scoping only (never a global mutable `CryptoConfig`), zero weakening of core XML defenses (DTD ban, `VerifiedXmlSelection` XSW binding, strict transforms, bounded quotas, pinned trust policies, `CryptographicOperations.ZeroMemory`), and independent symmetric/hash evolution.

---

## Quarantined Legacy & Carequality / TEFCA Opt-In (`CoreXml.Cryptography.Legacy`)

Weak and retired algorithms (`RSA-SHA1`, `SHA-1`, `AES-256/128-CBC` with ISO 10126 padding, `RSA PKCS#1 v1.5`, and `RSA-OAEP-MGF1P`) are **never** included in `CoreXml.Cryptography` or `CoreXml.CoreWCF.Security`. They ship strictly in the separate `CoreXml.Cryptography.Legacy` package with **zero global/ambient registration**.

### Threat-Model Caveats
- **`RSA-SHA1` / `SHA-1`:** Vulnerable to chosen-prefix SHA-1 collisions.
- **`AES-256-CBC` / `AES-128-CBC` (ISO 10126):** **Unauthenticated encryption (no MAC).** Vulnerable to ciphertext malleability and padding oracles if decryption errors or timing leak. `XmlLegacyCbcEncryptionProvider` uses branchless constant-time pad-length checks, uniform `CXML_SEC_DECRYPTION_FAILED` failures, and `CryptographicOperations.ZeroMemory`; use `XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(...)` when peers support outer signatures.
- **`RSA-1.5` / `RSA-OAEP-MGF1P`:** Vulnerable to Bleichenbacher / Manger adaptive oracle attacks. All unwrap errors return uniform `CXML_SEC_DECRYPTION_FAILED`.

### Carequality & TEFCA Opt-In Recipes (`CXML9004`, `CXML9006`)
Isolate legacy adapters and scope `#pragma warning disable CXML9004` strictly to the interop boundary so modern and post-quantum routes in the same process never downgrade. Guard unauthenticated legacy AES-CBC usage with `XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(...)` to satisfy `CXML9006`:

```csharp
#pragma warning disable CXML9004 // Isolated Carequality/TEFCA healthcare interop route.
// Carequality: outbound RSA-SHA1/SHA-1; inbound RSA-SHA1 | RSA-SHA256; TLS 1.2-only replies (ResponseProtection = null).
var cqSamlOut = XmlLegacyProfiles.CarequalitySamlOutbound;
var cqSamlIn = XmlLegacyProfiles.CarequalitySamlInbound;
var cqBasic256 = XmlLegacyProfiles.CarequalityWsSecurityBasic256;

// TEFCA: outbound RSA-SHA256/SHA-256; inbound SAML fallback RSA-SHA1 | RSA-SHA256.
var tefcaSamlOut = XmlLegacyProfiles.TefcaSamlOutbound;
var tefcaSamlIn = XmlLegacyProfiles.TefcaSamlInbound;
var tefcaBasic256Sha256 = XmlLegacyProfiles.TefcaWsSecurityBasic256Sha256;

// Legacy encryption (only when peer requires AES-256-CBC ISO 10126 + RSA-1.5 / RSA-OAEP-MGF1P).
var legacyEnc = XmlLegacyProfiles.LegacyAes256CbcRsa15Encryption;
#pragma warning restore CXML9004
```

### Rolling Eviction Migration Guide (`1.0 -> 2.0 -> 3.0`)
1. **`1.0`:** Audit `CXML9001–CXML9009` diagnostics. Migrate active endpoints to strict classical (`RSA >= 3072`, `P-384/P-521`, `AES-256-GCM`, `SHA-384/512`) or preview PQ presets (opt in to `CXML9008` in `.editorconfig` to locate classical presets with PQ/transition equivalents). Keep Carequality/TEFCA routes quarantined via `CoreXml.Cryptography.Legacy`, guarded by `CXML9006` and `CXML9009`. Pre-mirrored `Stage2ClassicalMirrorSignature` / `Stage2ClassicalMirrorEncryption` (`RSA-2048`, `P-256`, `AES-128-GCM`) let teams validate the eviction seam early.
2. **`2.0`:** Stage-2 classical algorithms are evicted from core and resolved only by attaching `Legacy`. `RSA-3072`, `P-384/P-521`, and `Ed25519`/`X25519` enter Stage 2 deprecation.
3. **`3.0`:** Remaining classical asymmetric algorithms move to `Legacy`; core retains post-quantum asymmetric primitives (`ML-DSA`, `ML-KEM`, `SLH-DSA`) plus quantum-safe symmetric/hashes (`AES-256-GCM`, `SHA-384/512`).

---

## Safe Consumption Pattern

### Strict Classical (`StrictClassicalV1`) & FIPS-Host Presets

`CoreXml` emits `CXML9001` whenever callers omit `SignatureProfile` / `Profile` (or explicitly pass `null` to `XuaSamlValidationOptions.SignatureProfile`) and silently inherit Stage-2 (`RSA-2048` / `P-256`) defaults. Explicitly select strict classical presets (`RSA >= 3072`, `P-384/P-521`, `SHA-384/512`, `AES-256-GCM`) for new regulated deployments:

```csharp
var xuaOptions = new XuaSamlValidationOptions
{
    SignerTrustPolicy = trustPolicy,
    ValidIssuers = ["https://idp.example.org"],
    ValidAudiences = ["https://api.example.org"],
    SignatureProfile = XmlSignatureProfile.Saml2EnvelopedStrictClassicalV1,
    ReplayCache = sharedReplayCache,
};

var saml2Options = new Saml2VerificationOptions
{
    SignatureProfile = Saml2SignatureProfiles.StrictClassicalV1,
    ReplayCache = sharedAsyncReplayCache,
    ExpectedAudience = "https://sp.example.org",
    ExpectedRecipient = "https://sp.example.org/acs",
};

var wsSecOptions = new WsSecuritySoapValidationOptions
{
    Profile = WsSecuritySoapProfile.Soap12SignedBodyAndTimestampStrictClassicalV1,
    SignerTrustPolicy = trustPolicy,
    ReplayCache = sharedReplayCache,
};

var attachmentOptions = new SoapAttachmentValidationOptions
{
    Profile = SoapAttachmentSecurityProfile.MtomXopBinarySignedStrictClassicalV1,
    SignerTrustPolicy = trustPolicy,
    ReplayCache = sharedReplayCache,
};
```

> **FIPS-validated host providers:** `CoreXml` delegates raw cryptographic operations (`RSA`, `ECDsa`, `AesGcm`, `IncrementalHash`, `X509Certificate2`) to the host .NET runtime's OS provider (Windows CNG FIPS or Linux OpenSSL FIPS provider). Enabling `StrictClassicalV1` enforces stronger key/hash floors at the XML protocol layer; FIPS 140-3 compliance requires configuring FIPS-validated mode on the host OS/runtime and managing private keys in an HSM or KMS.

1. **Always consume verified output, never the raw untrusted buffer:**
   ```csharp
   using VerifiedXmlSelection verified = XmlEnvelopedSignature.Verify(
       wireUtf8,
       XmlTargetSelector.ForIdentifiedElement(
           new XmlExpandedName("PurchaseOrder", "urn:example:orders"),
           XmlIdAttributeRule.Id),
       trustPolicy);

   // Deserialize ONLY from verified.Deserialize<T>(MyXmlContext.Default)
   // or verified.OpenVerifiedDocument().
   PurchaseOrder? order = verified.Deserialize<PurchaseOrder>(MyXmlContext.Default);
   ```
2. **Pin trust explicitly:** Supply a `PinnedCertificateTrustPolicy`, `X509ChainTrustPolicy` (with explicit `TrustedRootCertificates`, optional `OfflineCrls`, and `AllowedSubjectNames` / `AllowedDnsNames` / `AllowedUriNames`), or custom `IXmlSignerTrustPolicy` enforcing validity windows, key usage (`DigitalSignature`), and minimum key sizes. Never trust unvalidated embedded `<ds:X509Certificate>` elements.
3. **Bound resources explicitly:** Configure `XmlSecurityLimits` (`MaxInputBytes`, `MaxDepth`, `MaxAttributesPerElement`, `MaxReferences`, `MaxDecodedBase64Bytes`, `MaxExpandedCanonicalBytes`, `MaxAggregateWorkUnits`) and `XmlSecurityAdmissionGate` for concurrent endpoints.
4. **Dispose results promptly:** `VerifiedXmlSelection`, `VerifiedBinarySelection`, `VerifiedXmlSignatureBundle`, `DecryptedXmlResult`, `DetachedEncryptedBinaryResult`, and `DetachedDecryptedBinaryResult` zero their pooled backing buffers with `CryptographicOperations.ZeroMemory` on `Dispose()`.

---

## Servicing, Dependency Auditing & Upgrade Checklist

1. **Keep .NET runtime servicing current:** `CoreXml.Cryptography` delegates raw cryptographic primitives (`RSA`, `ECDsa`, `AesGcm`, `IncrementalHash`, `X509Certificate2`) to the host .NET runtime / OpenSSL / CNG provider. For framework-dependent apps, update the host shared framework (e.g., `.NET 10.0.16+` / `.NET 11.0.1+`); for self-contained / NativeAOT apps, rebuild with the latest serviced SDK/runtime pack.
2. **Audit packages on every release candidate:**
   ```bash
   dotnet list package --vulnerable --include-transitive
   ```
   Confirm `Microsoft.IdentityModel.Tokens.Saml`, `CoreWCF.*`, and `Microsoft.Bcl.Cryptography` carry no open advisories when deploying `CoreXml.CoreWCF.Security`.
3. **Review release qualification & benchmark evidence:** Interoperability summaries, NativeAOT status, and stage/SIMD benchmark highlights are recorded below and in [BENCHMARKS.md](BENCHMARKS.md).

---

## Measured Performance & Allocation Highlights (`2fd45ae0`)

Measured on Linux x64 (Ryzen 9 5900X AVX2, `.NET 10.0.8` and `.NET 11.0.1`) against platform `System.Security.Cryptography.Xml` (`XmlDocument` + `XmlDsigExcC14NTransform` + `SignedXml`), distinguishing streaming `O(depth × width)` scratch, pooled working set / RSS, and per-op GC allocations (see [BENCHMARKS.md](BENCHMARKS.md) for overview and reproduction links):

| Workload / Operation | Baseline (Platform / Prior) | `CoreXml` (`2fd45ae0`) | Improvement |
| --- | ---: | ---: | ---: |
| **Streaming Exc-C14N + SHA-256** (`16.63 MiB`, `.NET 10` / `.NET 11`) | `424.9 ms` / `435.9 ms` · `674.17–674.16 MiB` (`4,333 Gen0/1k`) · `869–953 MiB` RSS | **`77.4 ms` / `79.0 ms` · `2.81 KiB` (`0 Gen0`) · `447–466 MiB` RSS** | **5.49×–5.52× faster · 245,285×–245,286× less GC alloc · ~2.0× lower RSS** |
| **Enveloped XMLDSig Verify** (`16.63 MiB`, `.NET 10` / `.NET 11`) | `905.9 ms` / `821.9 ms` · `906.90 MiB` (`6,000–6,667 Gen0/1k`) · `1,246–948 MiB` RSS | **`213.3 ms` / `214.8 ms` · `18.78 KiB` (`0 Gen0`) · `517–410 MiB` RSS** | **3.83×–4.25× faster · 49,446× less GC alloc · 2.31×–2.41× lower RSS** |
| **Bounded Security Preflight** (`16.63 MiB`, `.NET 10` / `.NET 11`) | `66.3 ms` / `68.1 ms` · `11.63–11.61 KiB` (prior) | **`55.2 ms` / `54.1 ms` · `4.52–4.54 KiB` (`0 Gen0`) · `306–310 MiB` RSS** | **-16.8% to -20.7% p50 · -60.9% to -61.1% GC alloc vs. prior** *(17,697× vs. initial baseline)* |
| **Enveloping `<ds:Object>` Verify** (`4 KiB`, `.NET 11`) | `943.8 µs` · `370.6 KiB` (`SignedXml`) | **`199.8 µs` · `20.2 KiB` (`0 Gen0`)** | **4.72× faster · 18.3× less GC alloc** |
| **Detached Base64 Stream Verify** (`1 MiB` decoded / `1.37 MiB` wire, `.NET 11`) | N/A (not 1-pass streaming in `SignedXml`) | **`763.4 µs` (`1.28 GiB/s` decoded · `1.75 GiB/s` wire) · `17.1 KiB` (`0 Gen0`)** | **SIMD Base64 whitespace compaction + decode + SHA-256** |
| **Detached Binary Stream Verify** (`16 MiB`, `.NET 11`) | N/A (not 1-pass streaming in `SignedXml`) | **`7.63 ms` (`>2.0 GiB/s`) · `16.8 KiB` (`0 Gen0`)** | **1-pass streaming over `Stream` / `PipeReader`** |
| **XML Encryption 1.1 Decrypt** (`1 MiB`, `.NET 11`) | `StringBuilder` + `ArrayPool` doubling (prior implementation) | **`4.82 ms` · `1.05 MiB` (`0 Gen0`) · `203.2 MiB` RSS** | **Direct UTF-8 SIMD Base64 compaction + decode** |
| **WS-Security SOAP 1.2** (`SignedOnly` protect / validate, `.NET 11`, p50) | `763.4 µs` / `111.6 KiB` · `529.8 µs` / `148.6 KiB` (prior) | **`864.5 µs` / `87.4 KiB` · `578.0 µs` / `106.2 KiB` (`0 Gen0`)** | **-21.7% / -28.6% GC alloc vs. prior** |

---

## Post-Optimization Stage Deltas (`2020cc54` vs. `65414b54`, `--stages-only`)

Measured sequentially via `CoreXml.Cryptography.Benchmarks.dll --stages-only` on Linux x64 (Ryzen 9 5900X AVX2, `.NET SDK 11.0.101`, `.NET 10.0.8`), comparing `2020cc54` (identical SIMD/security/serialization code prior to final harness/tools cleanup `088d9ea5`) against the `65414b54` baseline. These single-stage micro-metrics are distinct from the full-process comparison against `SignedXml` above:

| Suite / Workload / Stage | Baseline (`65414b54`) | Optimized (`2020cc54`) | Time Delta | Alloc Delta |
| --- | ---: | ---: | ---: | ---: |
| `xua-stages / xua-saml-envelope / stx-utf8-preflight` | `263.1 µs` · `5,320 B` | **`253.3 µs` · `2,792 B`** | `-3.7%` | **-47.5%** |
| `xua-stages / xua-saml-envelope / stx-enveloped-verify` | `1,306.4 µs` · `23,763 B` | **`649.7 µs` · `6,563 B`** | **-50.3%** | **-72.4%** |
| `xua-stages / xua-saml-envelope / stx-xua-single-verify` | `1,771.5 µs` · `112,403 B` | **`1,089.0 µs` · `72,035 B`** | **-38.5%** | **-35.9%** |
| `xua-stages / xua-saml-envelope / stx-xua-dual-verify` | `2,927.1 µs` · `260,727 B` | **`1,371.0 µs` · `167,200 B`** | **-53.2%** | **-35.9%** |
| `workload / soap-body-iti55 / stx-exc-c14n-sha256` | `321.2 µs` · `3,533 B` | **`198.4 µs` · `589 B`** | **-38.2%** | **-83.3%** |
| `workload / clinical-4k / stx-enveloped-verify` | `1,364.1 µs` · `21,337 B` | **`628.1 µs` · `5,241 B`** | **-54.0%** | **-75.4%** |
| `workload / clinical-4k / stx-enveloped-sign` | `1,927.7 µs` · `22,932 B` | **`894.3 µs` · `14,036 B`** | **-53.6%** | **-38.8%** |
| `workload / ns-wide-64ns-48attr / stx-exc-c14n-sha256` | `3,474.2 µs` · `28,637 B` | **`2,357.9 µs` · `13,549 B`** | **-32.1%** | **-52.7%** |
| `workload / ns-wide-64ns-48attr / stx-exc-c14n-sha256-segmented-4k` | `5,564.0 µs` · `28,637 B` | **`2,329.2 µs` · `13,549 B`** | **-58.1%** | **-52.7%** |
| `workload / clinical-64k / stx-utf8-preflight` | `1,952.9 µs` · `4,704 B` | **`344.3 µs` · `2,288 B`** | **-82.4%** | **-51.4%** |
| `workload / clinical-64k / stx-exc-c14n-sha256` | `4,765.0 µs` · `2,848 B` | **`1,607.8 µs` · `264 B`** | **-66.3%** | **-90.7%** |
| `workload / clinical-64k / stx-enveloped-verify` | `2,196.4 µs` · `21,052 B` | **`1,550.9 µs` · `5,196 B`** | **-29.4%** | **-75.3%** |
| `workload / clinical-64k / stx-enveloped-sign` | `4,794.2 µs` · `86,323 B` | **`1,708.0 µs` · `77,547 B`** | **-64.4%** | **-10.2%** |
| `streaming-685 / enveloping-xml-4k / stx-enveloping-verify` | `532.3 µs` · `22,569 B` | **`190.6 µs` · `6,625 B`** | **-64.2%** | **-70.6%** |
| `streaming-685 / multiref-soap-3ref / stx-multiref-verify` | `1,105.7 µs` · `53,521 B` | **`322.9 µs` · `11,905 B`** | **-70.8%** | **-77.8%** |
| `workload / clinical-1mb / stx-utf8-preflight` | `9,024.7 µs` · `4,704 B` | **`4,872.1 µs` · `2,264 B`** | **-46.0%** | **-51.9%** |
| `workload / clinical-1mb / stx-exc-c14n-sha256` | `13,774.2 µs` · `2,838 B` | **`5,759.7 µs` · `254 B`** | **-58.2%** | **-91.0%** |
| `xmlenc-686 / xmlenc-element-1mb / stx-xmlenc11-encrypt` | `11,522.5 µs` · `9,523,497 B` | **`6,212.5 µs` · `2,900,828 B`** | **-46.1%** | **-69.5%** |
| `wssec-688 / soap12-iti55-signed-only / stx-wssec-validate` | `509.1 µs` · `111,078 B` | **`336.5 µs` · `31,126 B`** | **-33.9%** | **-72.0%** |
| `att-689 / mtom-2doc-2mb-signed-inmem / stx-att-validate` | `3,997.9 µs` · `6,412,022 B` | **`2,527.5 µs` · `2,135,918 B`** | **-36.8%** | **-66.7%** |
| `att-689 / mtom-2doc-2mb-signed-diskspill / stx-att-protect` | `3,454.7 µs` · `2,105,804 B` | **`2,965.7 µs` · `44,895 B`** | **-14.2%** | **-97.9%** |
| `att-689 / mtom-2doc-2mb-signed-diskspill / stx-att-validate` | `3,954.9 µs` · `546,573 B` | **`3,263.5 µs` · `158,557 B`** | **-17.5%** | **-71.0%** |
| `workload / clinical-16mb / stx-exc-c14n-sha256` | `86,305.9 µs` · `2,890 B` | **`82,986.3 µs` · `306 B`** | `-3.8%` | **-89.4%** |
| `workload / clinical-16mb / stx-enveloped-verify` | `236,121.4 µs` · `21,258 B` | **`207,373.9 µs` · `5,258 B`** | **-12.2%** | **-75.3%** |
