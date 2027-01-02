# Security Policy

## Supported Versions & Terms

`CoreXml` is a pre-1.0, non-commercial open-source project (`0.5.0` pre-release, spanning all 51 packable packages) licensed under the [MIT License](LICENSE). It is provided **"AS IS"**, without warranty of any kind, guaranteed response SLA, or commercial support obligation.

- Fixes target only the latest release on `main`; earlier `0.x` releases do not receive backports.

## Default XML Security Posture

`CoreXml` adopts a security-focused default posture against common XML parsing risks across core serialization, DOM, and companion security packages ([Cryptography & SOAP Security](docs/CRYPTOGRAPHY.md), [Fuzzing Runbook](docs/ENGINEERING.md#fuzzing-and-security-audit-runbook)):
- **DTD processing is disabled by default** (`XmlSerializerOptions.AllowDtd == false`), preventing XXE and DTD entity expansion attacks unless explicitly enabled. `Utf8XmlReader` always fails closed with `XmlProcessingFailureKind.DtdProhibited`.
- **External DTDs and external entities are refused** by the owned XML reader even when `AllowDtd = true`, unless an explicit bounded `ExternalDtdResolver` (`IXmlExternalResourceResolver` + `XmlExternalDtdLimits`) is configured.
- **Bounded depth and entity expansion quotas** (`MaxDepth`, character expansion limits, `MaxNamespaceDeclarations`, and typed `Dom.XmlDocument` quota exceptions via `XmlProcessingException` / `XmlProcessingFailureKind`) stop recursive entity and billion-laughs payloads.
- **Strict UTF-8 / UTF-16 validation** rejects malformed byte sequences, unpaired surrogates, NUL/C0 control bytes, and BOM/encoding mismatches.
- **Hardened Cryptography & CoreWCF.Security defaults:** `CoreXml.Cryptography` and `CoreXml.CoreWCF.Security` permanently reject legacy SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5, external URIs, DTDs, and `ds:RetrievalMethod`, enforce `XmlSecurityLimits`, `X509ChainTrustPolicy` (custom root anchors + offline DER CRL + anti-SSRF local anchor gating), unified async replay protection (`IXmlAsyncReplayCache` / `BoundedXmlReplayCache`), privacy-safe audit callbacks & telemetry (`XmlSecurityAuditEvent` / `XmlSecurityTelemetry`), and run pre-dispatch SOAP 1.2 validation before CoreWCF operation execution.
- **Memory, spill & failure-path scrubbing (`0.4.0`–`0.5.0`):** Pooled byte and char buffers are wiped via `ZeroingArrayPool` (`CryptographicOperations.ZeroMemory` before `ArrayPool<T>.Return`, covering oversized arrays) and public `XmlZeroingMemoryPool.Shared` (`MemoryPool<T>.Shared` banned in `src/`), `Reset()` wipes residual slices on reusable writers/transcoders, non-pooled `char[]` parser/writer buffers are zeroed on disposal, MTOM/AS4/SOAP disk spills encrypt at rest with per-file ephemeral AES-256-GCM keys (`XmlEncryptedTempFile`), serializer/protocol exceptions scrub untrusted wire values (`CoreXmlOptions.IncludeDetailedErrorMessages` defaults to `false`; `PrivacySafeDiagnostics` across publishing/EPUB packages), failure/unwind paths across all 51 packages are hardened with abort-and-scrub cleanup (`FastUtf8Buffer.AbortAndDispose`, `XmlStreamBufferWriter.Abort`, `XmlPooledBufferWriter.MaxBytesExceeded`) enforced by compile-time internal rules `CXMS001`–`CXMS010` and fault-injection regressions, and packaged analyzers `CXML1015`/`CXML6010` flag unzeroed caller-owned buffers.
- **Regulated deployments:** See the [Regulated Healthcare & Enterprise Deployment Hardening Guide](docs/REGULATED-HARDENING.md) for managed .NET memory boundaries, required host/OS controls, and explicit non-certification disclaimers.

### Scope Boundaries

Explicit caller opt-ins that relax the default posture—such as enabling `AllowDtd = true`, supplying custom external resource resolvers, raising or disabling depth/size/entity quotas or `XmlSecurityLimits`, or opting into `CoreXml.Cryptography.Legacy`—are caller configuration choices outside the default security posture.

## Reporting an Incident

Please **do not** open a public GitHub issue. Report the incident using GitHub Security Advisories (**Security -> Advisories -> [Report a vulnerability](https://github.com/ChaseDRedmon/CoreXml/security/advisories/new)**) on this repository.

- Include a minimal, synthetic/anonymized reproduction XML snippet, affected package and version, and expected vs. actual behavior.
- **Do not** include any real PHI, PII, production credentials, or other confidential or privileged information in your report or reproduction payload.
