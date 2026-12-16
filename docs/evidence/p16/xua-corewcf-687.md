# P16.7 Evidence Report — IHE XUA SAML 2.0 Pre-Dispatch Validation for CoreWCF (`#687`)

**Issue:** `#687` (Phase 4A of `#680` / Milestone P16)
**Date:** 2026-12-16
**Host:** Linux x64 (`CachyOS`, 24 logical CPUs)
**Runtimes:** `.NET 10.0.8` & `.NET 11.0.1` (`CoreWCF 1.9.2`, `Microsoft.IdentityModel.Tokens.Saml 8.25.0`)
**Evidence CSVs (gitignored):** `artifacts/p16-687-xua/stages-net10.csv`, `artifacts/p16-687-xua/stages-net11.csv`

---

## 1. CoreWCF Intercept Boundary & Package Architecture

- **Package Separation:** Implemented in standalone optional package `System.Text.Xml.CoreWCF.Security` (inside `System.Text.Xml.CoreWCF.slnx`), keeping core `System.Text.Xml`, `System.Text.Xml.Cryptography`, and `System.Text.Xml.CoreWCF` completely free of `Microsoft.IdentityModel.*` and ASP.NET Core middleware coupling.
- **Why Pre-Dispatch ASP.NET Core Middleware Before `UseServiceModel(...)`:**
  - CoreWCF `1.9.2` (`CustomBinding` + `TextMessageEncodingBindingElement`) parses incoming SOAP 1.2 envelopes into a buffered `CoreWCF.Channels.Message` (`XmlDictionaryReader`) before `IDispatchMessageInspector.AfterReceiveRequest` executes, normalizing whitespace and namespace prefixes needed for exact XMLDSig Exclusive C14N and allowing SOAP header/body processing before authentication.
  - Registering `app.UseSystemTextXmlXuaSecurity(options)` **before** `app.UseServiceModel(...)` validates the original UTF-8 wire bytes with full whitespace and namespace context intact, rejects failed requests with a spec-compliant SOAP 1.2 Fault (`s:Sender` + `wsse:FailedAuthentication` / `wsse:InvalidSecurity`) with **zero CoreWCF dispatch**, rewinds the exact wire bytes for CoreWCF (`stock`, `[UseSystemTextXml]` reflection, and `[UseSystemTextXml(typeof(CarequalityXmlContext))]` generated), and projects the authenticated `ClaimsPrincipal` to `HttpContext.User` + `AuthenticatedXuaContext` in `HttpContext.Features`.

---

## 2. Supported Profile & Actor Responsibilities

| Responsibility | Enforced By | Exact Policy / Behavior |
| --- | --- | --- |
| **SOAP 1.2 & WS-Security Envelope** | `XuaSamlAssertionValidator` | Single `<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">`, single `<s:Header>`, single `<s:Body>`, single `<wsse:Security>` direct child of `<s:Header>` with `s:mustUnderstand="1"` (or `"true"`) and expected/absent `s:role`, single direct `<saml:Assertion Version="2.0" ID="...">`. |
| **XMLDSig & Signer Trust** | `XmlEnvelopedSignature.Verify` (`Saml2EnvelopedRsaSha256V1`) | Document-wide `ID` uniqueness (blocks XSW duplicate-ID injection), DTD prohibition, bounded `XmlSecurityLimits`, exact `[EnvelopedSignature, ExclusiveC14n10WithoutComments]` transforms, `RSA-SHA256`, and caller `IXmlSignerTrustPolicy` (pinned certificates, key rotation sets, or `X509ChainTrustPolicy`). |
| **SAML 2.0 Token Policy & Claims** | `Saml2SecurityTokenHandler` (over verified assertion bytes only) | Exact `ValidIssuers`, strict `ValidAudiences` (`IgnoreTrailingSlashWhenValidatingAudience = false`), `NotBefore`/`NotOnOrAfter`/`IssueInstant`/`ClockSkew` via `TimeProvider`, single `urn:oasis:names:tc:SAML:2.0:cm:bearer` `SubjectConfirmation`, optional `Recipient`/`InResponseTo`, and ordered attribute projection (`organization`, coded HL7 `Role`, `purposeofuse`, `NameIdentifier`, `subject-id`). |
| **Replay Prevention** | `IXmlReplayCache` (`BoundedMemoryReplayCache`) | Atomic, thread-safe `TryAdd(SHA-256(Issuer + "\0" + AssertionId), NotOnOrAfter + ClockSkew, nowUtc)` with bounded `MaxEntries` and expiry sweeping; fails closed (`503 ServiceUnavailable` + SOAP 1.2 Fault, `0` dispatches) when saturated or unavailable. |
| **Privacy-Safe Faults & Audits** | `Soap12FaultWriter` & `SoapSecurityAuditEvent` | Emits stage, constant failure code, SHA-256 replay-key hash, and signer thumbprint only — **never** logs raw SAML tokens, claims, signatures, or patient/clinical XML. |
| **Endpoint / Transport / Authorization** | Host Application | TLS/mTLS transport enforcement, certificate lifecycle/revocation, partner onboarding, and authorization decisions reading exclusively from `HttpContext.User` / `AuthenticatedXuaContext.Principal` (never from deserialized SOAP DTOs). |
| **SOAP Body Protection Boundary** | **Explicitly Out of Scope for XUA Alone** | `AuthenticatedXuaContext.SoapBodyIsProtected` is always `false`; tests explicitly verify that altering `<s:Body>` under an intact signed SAML assertion is NOT caught by assertion-only XUA (addressed by `#688` WS-Security body/header signatures). |

---

## 3. Single-Verifier vs. Dual-Verifier Evaluation (`#681` + `#687`)

Measured on the identical `7,055 B` (`6.89 KiB`) IHE XUA SOAP 1.2 envelope (`tools/XuaVerification/fixtures/intact.xml`) in `artifacts/p16-687-xua/stages-net{10,11}.csv`:

| Verification Route | `.NET 10.0.8` Mean (µs) | `.NET 10.0.8` p95 (µs) | `.NET 10.0.8` Alloc / Op | `.NET 11.0.1` Mean (µs) | `.NET 11.0.1` p95 (µs) | `.NET 11.0.1` Alloc / Op | Gen0 / 1k (`.NET 11`) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `full-reference-double-verify` (`#574` `XmlDocument` + `SignedXml` + `Saml2`) | `1,333.7` | `2,197.8` | `491.8 KiB` (`503,615 B`) | `1,354.5` | `1,901.9` | `491.5 KiB` (`503,304 B`) | `60.0` (40 Gen1, 20 Gen2) |
| **`stx-xua-single-verify`** (**Default:** native `XmlEnvelopedSignature` + `Saml2` policy) | **`1,288.4`** | **`1,335.7`** | **`135.2 KiB`** (`138,463 B`) | **`958.6`** | **`981.6`** | **`135.2 KiB`** (`138,439 B`) | **`0.0`** |
| `stx-xua-dual-verify` (native `XmlEnvelopedSignature` + secondary `Saml2` XMLDSig) | `2,111.4` | `2,249.0` | `314.6 KiB` (`322,119 B`) | `1,580.5` | `1,683.9` | `314.6 KiB` (`322,185 B`) | `33.3` |
| `stx-enveloped-verify` (crypto/preflight stage only) | `889.5` | `925.7` | `56.0 KiB` (`57,307 B`) | `630.1` | `656.8` | `55.9 KiB` (`57,291 B`) | `0.0` |
| `xmldoc-plus-saml2-single-verify` (bare DOM + `Saml2`, no preflight/SOAP checks) | `563.5` | `585.7` | `192.0 KiB` (`196,598 B`) | `541.4` | `560.2` | `192.0 KiB` (`196,659 B`) | `0.0` |

**Findings:**
- **Behavioral Parity:** Both `SingleVerify` and `DualVerify` pass the exact same 42-case Kestrel/CoreWCF positive + negative matrix (`stock`, `reflection`, `generated` × `extraNs` × 7 cases = 84 round-trips) with identical accept/reject decisions and identical projected `ClaimsPrincipal` claims.
- **Performance & Allocation Win:** `stx-xua-single-verify` cuts allocations by **`3.64×`** vs. the `#574` legacy receiver (`135.2 KiB` vs `491.5 KiB`), eliminates GC pressure on `.NET 11` (`0.0 Gen0` vs `60 Gen0 / 40 Gen1 / 20 Gen2`), improves `.NET 11` latency by **`1.41×`** (`958.6 µs` vs `1,354.5 µs`) and `.NET 10` p95 tail latency by **`1.65×`** (`1,335.7 µs` vs `2,197.8 µs`), and avoids the **`39%` latency / `2.33×` allocation penalty** of `DualVerify` while feeding `Saml2SecurityTokenHandler` strictly the canonicalized verified assertion bytes from `XmlEnvelopedSignature.Verify`.

---

## 4. Verification Summary

- `tests/System.Text.Xml.CoreWCF.Security.Tests` (`XuaCoreWcfEndToEndTests`): **`5/5`** test cases per TFM (**`10/10`** total across `net10.0` and `net11.0`, `0` skipped, `0` warnings), covering:
  - All 3 CoreWCF dispatch paths (`stock`, `reflection`, `generated`) over real Kestrel loopback against `tools/XuaVerification/fixtures/` (`intact`, `changed`, `untrusted`, `expired`, `audience`, `missing`, `double`, with and without extra outer namespaces) in both `SingleVerify` and `DualVerify`.
  - Extended negative & lifecycle cases: wrong issuer, future `NotBefore`, future `IssueInstant`, non-bearer `SubjectConfirmation`, key rotation & retirement, misplaced assertion in `<s:Body>`, ambiguous duplicate `ID` in `<s:Body>`, missing `mustUnderstand`, unexpected `s:role`, `Recipient` / `InResponseTo` mismatch, Stage 1 `MaxNamespaceBindings` limit, `PurposeOfUse` + ordered `organization` + coded HL7 `Role` claims, privacy-safe faults & audit events, and explicit `SoapBodyIsProtected == false` proof.
  - Middleware boundary hardening: case-insensitive `ProtectedPathPrefixes` enforcement with trailing-slash normalization, unprotected `/health` pass-through, `405 MethodNotAllowed` for non-POST, `413 PayloadTooLarge` SOAP 1.2 fault for oversized bodies, and clean propagation of downstream `XmlSecurityException` without spurious XUA re-auditing.
  - Simultaneous 12-way concurrent replay attack (`1` dispatched, `11` rejected with `401` SOAP 1.2 Fault), throwing replay cache fail-closed (`503`, `0` dispatched), and bounded expiry eviction.
- Clean `--no-incremental` Release builds verified on both `System.Text.Xml.slnx` and `System.Text.Xml.CoreWCF.slnx` (`0` warnings).
