# Regulated Healthcare & Enterprise Deployment Hardening Guide

> **Disclaimer (Non-Certification):** `CoreXml` is a pre-1.0, open-source library licensed under the [MIT License](../LICENSE) and provided **"AS IS"** without warranty, SLA, or certification. **A software library alone cannot confer HIPAA compliance, HITRUST CSF certification, SOC 2 attestation, or FIPS 140-3 accreditation.** Achieving regulatory compliance depends on your complete system architecture, operational procedures, legal agreements, and host/platform controls.

This guide defines the boundary between **controls enforced by `CoreXml` in code** and **host, OS, infrastructure, and application controls** required when deploying `CoreXml` in regulated healthcare or enterprise environments (for example, systems aligned with HIPAA Security Rule, HITRUST CSF, or NIST SP 800-53 Rev. 5).

---

## 1. Managed .NET Runtime Memory Boundaries (NIST SP 800-53 SC-4)

`CoreXml` enforces deterministic zeroing of pooled and owned byte/char buffers (`ZeroingArrayPool` calls `CryptographicOperations.ZeroMemory` over the full `byte[]` or `char[]` before `ArrayPool<T>.Return(..., clearArray: false)` so oversized buffers above a pool's maximum bucket size—such as `FastUtf8Buffer.s_largePool` `> 16 MiB` or `SharedArrayPool` `> 1 GiB`—are still scrubbed and dead-store elimination is resisted; `CXMS001` enforces `clearArray: true` everywhere outside `CoreXml.Internal.ZeroingArrayPool`, alongside `XmlZeroingMemoryPool.Shared`, `XmlPooledBufferWriter(zeroBuffersOnDispose: true)`, `XmlEncryptedTempFile` with ephemeral AES-256-GCM keys and zero-on-dispose, and `CryptographicOperations.ZeroMemory` across verified/decrypted result types).

However, **the managed .NET runtime imposes fundamental limits** that no managed library can eliminate:
- **Immutable `System.String`:** Once sensitive XML text, claims, or tokens are materialized as a `string`, the CLR prevents deterministic scrubbing until garbage collection and memory reuse.
- **GC compaction copies:** Moving garbage collection can relocate managed arrays and objects, leaving transient copies in reclaimed heap pages until overwritten by the runtime or OS.
- **JIT/CPU registers and thread stacks:** Intermediate scalar values reside temporarily in registers and stack frames.

**Recommended API practices:**
- Prefer UTF-8 streaming APIs (`Utf8XmlReader`, `XmlSerializer.DeserializeAsync(PipeReader, ...)`, `XmlPooledBufferWriter`) over `string`-based or `XmlDocument` overloads for sensitive payloads.
- Always wrap owned security results in `using` so pooled buffers and encrypted staging files are scrubbed and deleted promptly:
  - `VerifiedXmlSelection`
  - `VerifiedXmlSignatureBundle`
  - `DecryptedXmlResult`
  - `ValidatedSoapEnvelope`
  - `ValidatedSoapAttachmentPackage`
  - `As4ValidatedMessage`
- Pass `zeroInitialBufferOnDispose: true` when constructing `FastUtf8Buffer(Span<byte>, bool)` over stack-allocated scratch buffers that handle sensitive data. (Do not pass `true` when wrapping caller-owned output spans whose contents must survive `Dispose()`.)

---

## 2. Responsibility Boundary: Library vs. Host / Platform Controls

| Control Area | Enforced by `CoreXml` | Required Host / OS / Platform Controls |
| --- | --- | --- |
| **Cryptography & FIPS** | Strict allowlists (`StrictClassicalV1`: RSA >= 3072, P-384/P-521, SHA-384/512, AES-256-GCM); bans SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5 in default packages; `CXML9001`–`CXML9009` lifecycle analyzers | Enable OS/runtime FIPS-validated mode (Windows CNG FIPS or Linux OpenSSL FIPS provider); verify runtime servicing patches; store private keys in HSM/KMS with non-exportable handles |
| **Transport & Confidentiality** | XML Encryption 1.1 (AES-256-GCM + RSA-OAEP-SHA256 / ECDH-ES / opt-in ML-KEM); BREACH/CRIME warnings in compression codecs | Terminate TLS 1.3 (or mTLS where peer identity is required); do not compress attacker-controlled text alongside secrets/tokens/ePHI |
| **PKI & Revocation** | `X509ChainTrustPolicy` (custom root trust by default, anti-SSRF local anchor gate, `DisableCertificateDownloads = true`, intermediate CA RSA >= 2048 & NIST curve checks) and strict `X509OfflineCrlValidator` | Distribute pinned trust anchors and fresh CRLs/OCSP bundles securely; monitor CA expiration and certificate rotation; avoid ambient `Online` revocation in air-gapped networks |
| **Replay Protection** | `IXmlAsyncReplayCache` + `BoundedXmlReplayCache` (SHA-256 hashed keys, non-blocking async paths, fail-closed `As4ValidationOptions.ReplayCache` & `Saml2VerificationOptions.ReplayCache`) | For multi-instance / HA deployments, supply a **distributed, atomic** `IXmlAsyncReplayCache` (e.g., Redis/database with TTL >= assertion/timestamp lifetime + `2 * ClockSkew`) |
| **Temporary Staging (SC-4)** | `XmlEncryptedTempFile` encrypts spilled MTOM/AS4/XOP parts at rest with ephemeral AES-256-GCM keys, creates files with restrictive OS permissions, and deletes on dispose | Mount `StagingDirectory` (`XmlXopLimits.StagingDirectory`, `SoapAttachmentLimits.StagingDirectory`, `As4Limits.StagingDirectory`) on a private, ACL'd, encrypted filesystem (or encrypted RAM disk); alert on orphaned files after hard crashes |
| **Crash Dumps & Swap (SC-4)** | Zeroes pooled buffers and owned outputs deterministically (including fail-closed unwind/abort paths across all 51 packages via `FastUtf8Buffer.AbortAndDispose`, `XmlStreamBufferWriter.Abort`, and `CXMS001`–`CXMS010`); bans `unsafe`, `stackalloc`, and `clearArray: false` in library code | Disable unencrypted process core dumps (`DOTNET_DbgEnableMiniDump=0`, `ulimit -c 0`); enable encrypted swap/pagefile or disable swap on sensitive hosts |
| **Audit Logging & Telemetry (AU-2/AU-3)** | Privacy-safe `AuditCallback` (`XmlSecurityAuditEvent`, `SoapSecurityAuditEvent`, `FhirDirectoryAuditEvent`) + zero-cost-when-unobserved low-cardinality non-PHI BCL `ActivitySource`/`Meter` (`CoreXml`, `CoreXml.AspNetCore`, `CoreXml.CoreWCF`, `CoreXml.Security`, `CoreXml.Json.AspNetCore`) | Route audit callbacks and OpenTelemetry exporters to an immutable, access-controlled SIEM/audit store with synchronized NTP clocks and retention matching policy |
| **Error Handling (SI-11)** | Constant failure codes/messages across security, SAML, AS4, XAdES, MTOM, WS-Addressing, and encoding paths; `CoreXmlOptions.IncludeDetailedErrorMessages` defaults to `false`; `PrivacySafeDiagnostics` across publishing/EPUB packages; `CXMS010` bans raw caught-exception interpolation | Keep `IncludeDetailedErrorMessages = false` in production; ensure global ASP.NET Core exception handlers return generic `ProblemDetails` without stack traces or request bodies |

---

## 3. Recommended Production Configuration Checklist

1. **Select explicit `StrictClassicalV1` profiles** on all security options (`XuaSamlValidationOptions.SignatureProfile`, `Saml2VerificationOptions.SignatureProfile`, `WsSecuritySoapValidationOptions.Profile`, `SoapAttachmentValidationOptions.Profile`). Resolve any `CXML9001` diagnostics reported by `CoreXml.Analyzers`.
2. **Keep `CoreXmlOptions.IncludeDetailedErrorMessages = false`** (the default) in ASP.NET Core services so `ModelState` never echoes raw parsing/deserialization exceptions.
3. **Register pre-dispatch CoreWCF security middleware before `app.UseServiceModel(...)`** (`CXML5010`) and enforce strict `ProtectedPathPrefixes`, `AllowedActions`, `AllowedRecipients`, `ValidIssuers`, and `ValidAudiences`.
4. **Configure shared, distributed `IXmlAsyncReplayCache`** across replicas (and verify `Saml2VerificationOptions.ReplayCache` and `As4ValidationOptions.ReplayCache` are non-null, resolving `CXML8102` / `CXML8103`).
5. **Pin conservative resource and decompression bounds**:
   - Explicitly specify `maxDecompressedBytes` on `ZstandardPipeReader` (do not rely on defaults for high-risk endpoints; note parameterless/1–3-arg constructors default to `16 MiB`, while legacy 4-arg optional default preserves `long.MaxValue` for binary compatibility).
   - Pin `ZstandardDecompressionOptions.MaxWindowLog2 <= 27` (`CXML4060`).
   - Do not combine attacker-controlled text with secrets or ePHI in compressed HTTP (`ZstdXmlDictionary` / `dcz`) or encrypted AS4 GZip payloads (BREACH/CRIME).
6. **Wire structured audit callbacks & OpenTelemetry listeners**:
   - Subscribe to `XmlSecurityTelemetry.ActivitySourceName` / `XmlSecurityTelemetry.MeterName` (`"CoreXml.Security"`) and `FhirDirectoryTelemetry.ActivitySourceName` / `FhirDirectoryTelemetry.MeterName` (`"CoreXml.Json.AspNetCore"`).
   - Attach `AuditCallback` handlers on `XmlVerificationOptions`, `XmlDecryptionOptions`, `Saml2VerificationOptions`, `As4ValidationOptions`, `XadesVerificationOptions`, `XuaSamlValidationOptions`, `WsSecuritySoapValidationOptions`, `SoapAttachmentValidationOptions`, and `FhirDirectoryBridge`.
7. **Keep DTDs disabled (`AllowDtd = false`)** and keep `CoreXml.Cryptography.Legacy` isolated strictly to partner-mandated legacy routes guarded by `CXML9004`, `CXML9006`, and `CXML9009`.
8. **Run automated supply-chain and analyzer checks on every release candidate:**
   ```bash
   dotnet list package --vulnerable --include-transitive
   ```
   and treat `CXML*` security warnings as errors in CI.

---

## See Also

- [Security Policy](../SECURITY.md)
- [XML Cryptography & SOAP Security](CRYPTOGRAPHY.md)
- [Roslyn Analyzers & Code Fixes](analyzers/README.md)
- [Engineering Workflow](ENGINEERING.md)
