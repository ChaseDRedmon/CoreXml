# P16.11 Release Qualification, Interoperability, Dependency Audit & Release Evidence (`#691`)

- **Milestone / Issue:** P16 (`#680` / `#691`)
- **Qualified Candidate Commit:** `1944b5f2` (`main`) + `#691` qualification tests & docs
- **Host & Toolchain:** Linux x64 (24 logical CPUs), OpenSSL `4.1.1`, .NET SDK `11.0.101`, shared runtimes `.NET 10.0.8` & `.NET 11.0.1`, NativeAOT runtime packs `.NET 10.0.16` & `.NET 11.0.1`
- **Independent Peer Stacks:** Python `3.13.14` (`signxml 5.4.0`, `lxml 6.2.1`, `cryptography 51.0.1`), and .NET platform oracle (`System.Security.Cryptography.Xml` `10.0.0.0` / `11.0.0.0`, `Microsoft.IdentityModel.Tokens.Saml 8.25.0`, `CoreWCF 1.9.2`)
- **External Evidence Root (gitignored, retained outside source tree):** `artifacts/p16-691-qualification/`

---

## 1. Auditable Profile & Interoperability Matrix

All positive, negative, and unsupported cases are tracked separately. Synthetic keys and test certificates only; zero patient data, zero operational credentials, and zero network calls.

| Profile / Capability | Package | Versioned Algorithms & Parameters | Independent Peer & Version | Directions Verified | Runtimes | Suite Pass / Fail / Skipped | Explicit Limitations / Excluded Cases |
| --- | --- | --- | --- | --- | --- | --- | --- |
| **Preflight & Limits (`#682`)** | `System.Text.Xml.Cryptography` | DTD refusal, `MaxInputBytes`, `MaxDepth`, `MaxAttributesPerElement`, `MaxReferences`, `MaxDecodedBase64Bytes`, `MaxAggregateWorkUnits`, `XmlSecurityAdmissionGate` | Unit + deterministic hostile fuzzing | Inbound validation | `net10.0`, `net11.0` | Included in `61/0/0` × 2 TFMs | External DTDs/entities & general URI resolvers permanently disabled |
| **Streaming UTF-8 C14N (`#684` / `#305`)** | `System.Text.Xml.Cryptography` | `xml-exc-c14n#` (default, + `InclusiveNamespaces PrefixList`), `xml-exc-c14n#WithComments`, `REC-xml-c14n-20010315` | Python `lxml 6.2.1`, `signxml 5.4.0`, .NET `XmlDsigExcC14NTransform` | Canonical bytes & SHA-256/384/512 digest parity | `net10.0`, `net11.0` | Included in `61/0/0` × 2 TFMs | **C14N 1.1 (`xml-c14n11`) explicitly unsupported** (fails closed); historical Clark/Sun Draft 1 corpus (`XmlConformance`) kept strictly separate |
| **Enveloped XMLDSig 1.1 (`#683` / `#684`)** | `System.Text.Xml.Cryptography` | `rsa-sha256/384/512` (`>=2048`-bit), `sha256/384/512`, `[enveloped-signature, xml-exc-c14n#]` | Python `signxml 5.4.0` + `lxml 6.2.1` + `cryptography 51.0.1`; .NET `SignedXml` | **Bidirectional** (STX → Python & Python → STX) | `net10.0`, `net11.0` | Included in `61/0/0` × 2 TFMs | ECDSA sign/verify is unsupported (metadata-only); SHA-1, MD5, XPath, XSLT, external URIs rejected; unsigned sibling content excluded from `VerifiedXmlSelection` |
| **Streaming Enveloping, Detached & Multi-Ref (`#685`)** | `System.Text.Xml.Cryptography` | Enveloping `<ds:Object>` (XML + Base64), Detached (binary 1-pass `0 B` staging, Base64 1-pass, XML), Multi-Ref (`<= MaxReferences`) | Python `signxml 5.4.0` + .NET `SignedXml` digest parity | **Bidirectional** + holdback / 0-byte abort verification | `net10.0`, `net11.0` | Included in `61/0/0` × 2 TFMs | `<ds:SignedInfo>`-before-payload layouts bound staging to `MaxInputBytes`; `cid:` disabled unless `AllowContentIdReferences` enabled |
| **XML Encryption 1.1 (`#686`)** | `System.Text.Xml.Cryptography` | `aes256-gcm` / `aes128-gcm` (`#Element`, `#Content`), `rsa-oaep` (`sha256` + `mgf1sha256`), `IV[12] \|\| CT \|\| TAG[16]` | Python `cryptography 51.0.1` + `lxml 6.2.1` | **Bidirectional** (STX → Python & Python → STX) | `net10.0`, `net11.0` | Included in `61/0/0` × 2 TFMs | Legacy `aes-cbc` and `rsa-1_5` permanently rejected; encryption alone is explicitly marked non-sender-authenticating (`UnauthenticatedScope`) |
| **IHE XUA SAML 2.0 Middleware (`#687`)** | `System.Text.Xml.CoreWCF.Security` | Native `XmlEnvelopedSignature` + `Saml2SecurityTokenHandler 8.25.0` policy (`SingleVerify` default, `DualVerify` opt-in), `BoundedMemoryReplayCache` | CoreWCF `1.9.2` (`stock`/`reflection`/`generated`) + `IdentityModel 8.25.0` | End-to-end HTTP/SOAP 1.2 loopback | `net10.0`, `net11.0` | Included in `20/0/0` × 2 TFMs | `SoapBodyIsProtected == false` for XUA alone; CoreWCF/IdentityModel require CoreCLR (not NativeAOT) |
| **WS-Security 1.1.1 SOAP 1.2 (`#688`)** | `System.Text.Xml.CoreWCF.Security` | `SignedOnly` (5 `wsu:Id` refs) & `SignThenEncrypt` (`aes256-gcm` + `rsa-oaep-sha256`), protected responses & faults, combined XUA+Body | Python `signxml 5.4.0` + `cryptography 51.0.1`; CoreWCF `1.9.2` | **Bidirectional** (STX ↔ Python + CoreWCF loopback) | `net10.0`, `net11.0` | Included in `20/0/0` × 2 TFMs | SOAP 1.1 rejected; Encrypt-then-Sign rejected; unauthenticated HTTP `Content-Type` action smuggling rejected |
| **SwA 1.1.1 & MTOM/XOP Attachments (`#689`)** | `System.Text.Xml.CoreWCF.Security` | SwA `Attachment-Content-Only` & `Attachment-Complete`, MTOM/XOP `xop:Include href="cid:..."`, raw binary `AES-256-GCM`, non-seekable out-of-order multipart, disk spill | CoreWCF `1.9.2` (`stock`/`reflection`/`generated` loopback) + in-process SwA/MTOM tests | End-to-end CoreWCF HTTP/SOAP 1.2 multipart loopback | `net10.0`, `net11.0` | Included in `20/0/0` × 2 TFMs | Unreferenced extra MIME parts rejected; temp spill files wiped/deleted on every exit path; external Python SwA/MTOM peer not yet automated |

---

## 2. Negative Corpus & Bounded Deterministic Fuzzing (`SecurityQualificationTests`)

`tests/System.Text.Xml.Cryptography.Tests/SecurityQualificationTests.cs` adds explicit qualification coverage alongside the existing `156` P16 tests (bringing total P16 security tests to **`162/162` passing across `net10.0` and `net11.0`, `0` skipped, `0` warnings**):

- **Explicit Unsupported-Case Separation:** Verifies fail-closed rejection (`XmlSecurityFailureKind.UnsupportedAlgorithm`, `ProfileMismatch`, `InvalidInput`) for C14N 1.1, RSA-SHA1, XSLT transforms, AES-128-CBC / RSA v1.5, external `http://` reference URIs (zero network activity), and DTD/XXE declarations.
- **Bounded Deterministic Fuzzing (`seed = 20261216`, `400` adversarial iterations):**
  - `120` mutated enveloped signatures (bit flips, prefix truncations, random byte overwrites, structural injections `<!DOCTYPE>` / duplicate `Id` / bogus tags, trailing garbage).
  - `120` mutated XML Encryption 1.1 ciphertexts verifying **zero secret sentinel leakage** in exceptions or outputs and **zero caller buffer mutation**.
  - `60` mutated enveloping signatures through async `VerifyEnvelopingAsync`.
  - `100` hostile raw byte inputs (depth floods `> MaxDepth`, attribute floods `> MaxAttributesPerElement`, invalid UTF-8 overlongs `0xC0 0xAF`, random binary) directly into `XmlSecurityPreflight.Analyze` and `Utf8Canonicalizer.ComputeDigest`.
  - **Outcome:** `100%` deterministic termination, zero unhandled exceptions, zero plaintext leakage, and managed heap retention strictly `< 16 MiB` across all 400 iterations.

---

## 3. Clean Package Consumption, NativeAOT Execution & Artifact Hashes

Packed all five shipping packages at `0.1.0-qual691` into an isolated local feed (`artifacts/p16-691-qualification/feed/`) and restored/built/executed completely separate consumer applications against ONLY the `.nupkg` artifacts (no `ProjectReference`s):

| Packed Artifact (`artifacts/p16-691-qualification/feed/`) | SHA-256 |
| --- | --- |
| `System.Text.Xml.0.1.0-qual691.nupkg` | `8d8314ccd18c6259cd6d21c9e17a2ae54094be23064e2e261092be83b7b9e779` |
| `System.Text.Xml.SourceGeneration.0.1.0-qual691.nupkg` | `ca86dabeddf78c5133019d304d70f86890e4326982cbc00125afd55402377822` |
| `System.Text.Xml.Cryptography.0.1.0-qual691.nupkg` | `cfccc17705fe6146e55019480f5a175965ce9700b470fbb8cad37a5500418295` |
| `System.Text.Xml.CoreWCF.0.1.0-qual691.nupkg` | `22cbe1e6a4dec74e52beec50220f880bda69ffe96799701456fa77988e97eb5a` |
| `System.Text.Xml.CoreWCF.Security.0.1.0-qual691.nupkg` | `a7b5d81ce1109550f84f247a31f9ece7a544cc9ddc8da38c517b71fe5aa80193` |

### 3.1 Isolated Framework-Dependent Consumer (`System.Text.Xml.Cryptography` + `System.Text.Xml.CoreWCF.Security`)
- **Build:** `0 Warnings`, `0 Errors` (`TreatWarningsAsErrors=true`) on both `net10.0` and `net11.0`.
- **`.NET 10` Execution:** `FD_OK runtime=.NET 10.0.8 clr=10.0.8 verifiedLen=57 c14nLen=32 decLen=57`
  - Loaded assemblies: `System.Text.Xml 0.1.0.0`, `System.Text.Xml.Cryptography 0.1.0.0`, `System.Text.Xml.CoreWCF.Security 0.1.0.0`, `Microsoft.IdentityModel.Tokens.Saml 8.25.0.0`, `CoreWCF.Primitives 1.9.0.0`, `System.Security.Cryptography 10.0.0.0`.
- **`.NET 11` Execution:** `FD_OK runtime=.NET 11.0.1 clr=11.0.1 verifiedLen=57 c14nLen=32 decLen=57`
  - Loaded assemblies: `System.Text.Xml 0.1.0.0`, `System.Text.Xml.Cryptography 0.1.0.0`, `System.Text.Xml.CoreWCF.Security 0.1.0.0`, `Microsoft.IdentityModel.Tokens.Saml 8.25.0.0`, `CoreWCF.Primitives 1.9.0.0`, `System.Security.Cryptography 11.0.0.0`.

### 3.2 Isolated NativeAOT Consumer (`System.Text.Xml.Cryptography` + `System.Text.Xml.SourceGeneration`)
Tracked **trim/AOT diagnostics** separately from **actual compiled native execution** (`PublishAot=true`, `TreatWarningsAsErrors=true`, `ILLinkTreatWarningsAsErrors=true`, `IlcTreatWarningsAsErrors=true`, `linux-x64`):
- **`.NET 10` (`net10.0`):** `0` ILLink / ILC warnings; native binary executed cleanly:
  `AOT_OK runtime=.NET 10.0.16 digestHex=1DBD0B0C66D1BD19 sigLen=2107 encLen=2351`
- **`.NET 11` (`net11.0`):** `0` ILLink / ILC warnings; native binary executed cleanly:
  `AOT_OK runtime=.NET 11.0.1 digestHex=1DBD0B0C66D1BD19 sigLen=2107 encLen=2351`
- **Scope Boundary (No General AOT Claim):** NativeAOT verification applies strictly to `System.Text.Xml.Cryptography` paired with source-generated `XmlSerializerContext` contracts. Reflection `XmlSerializer` overloads and `System.Text.Xml.CoreWCF.Security` (which depends on `CoreWCF` and `Microsoft.IdentityModel`) are **not** NativeAOT-compatible.

---

## 4. Direct & Transitive Dependency Audit and 2026 Security Advisory Applicability

Ran `dotnet list System.Text.Xml.CoreWCF.slnx package --vulnerable --include-transitive` against `https://api.nuget.org/v3/index.json`:
- **Result:** **0 vulnerable packages** across all 16 projects in the solution.
- **`System.Text.Xml.Cryptography`:** **0 runtime NuGet dependencies** beyond `System.Text.Xml` (`Meziantou.Analyzer 3.0.346`, `Microsoft.CodeAnalysis.PublicApiAnalyzers 5.6.0`, and `Microsoft.NET.ILLink.Tasks` are build-time only).
- **`System.Text.Xml.CoreWCF.Security`:** Direct runtime packages `Microsoft.IdentityModel.Tokens.Saml 8.25.0`, `Microsoft.Bcl.Cryptography 10.0.16` (`net10.0`) / `11.0.1` (`net11.0`), plus transitive `CoreWCF.Http 1.9.2`, `CoreWCF.Primitives 1.9.2`, `Microsoft.IdentityModel.{Abstractions,Logging,Tokens,Xml} 8.25.0`, `System.Security.Cryptography.Pkcs 8.0.2` (`net10.0` only), `System.Security.Cryptography.ProtectedData 8.0.0`, `System.DirectoryServices* 8.0.0/8.0.2`, `System.Web.Services.Description 8.1.2`.

### Servicing Note on Shared Framework vs. Self-Contained Runtime Packs
Notice from Section 3 that on this host, framework-dependent `net10.0` loaded the host shared runtime **`.NET 10.0.8`**, while self-contained NativeAOT `net10.0` pulled the newer runtime pack **`.NET 10.0.16`**. Operators deploying framework-dependent hosts must keep the host shared runtime patched independently of NuGet package pins.

### Applicability Review of 2026 XML Security Advisories Cited in `#691`

| Advisory | Domain | Applicability to `System.Text.Xml.Cryptography` & `CoreWCF.Security` | Mitigation / Verification |
| --- | --- | --- | --- |
| **`GHSA-37gx-xxp4-5rgx`** | `System.Security.Cryptography.Xml` encrypted XML processing | **Not invoked at runtime.** `System.Text.Xml.Cryptography` has **zero** dependency on `System.Security.Cryptography.Xml` and implements bounded UTF-8 AES-GCM + RSA-OAEP-SHA256 directly (`XmlEncryption`). | Verified zero `System.Security.Cryptography.Xml` reference in packed `.nupkg` + bounded decryption fuzz tests (`SecurityQualificationTests`). |
| **`GHSA-r955-8q5j-3h83`** | `System.Security.Cryptography.Xml` `SignedXml` & C14N limits (and host `System.Private.Xml` surface) | **Not invoked at runtime by `System.Text.Xml.Cryptography`.** Both `Utf8Canonicalizer` (`#684`) and `XmlEnvelopedSignature` / `XmlStreamingSignature` (`#685`) run natively over `Utf8XmlReader` with explicit `XmlSecurityLimits`. Under `System.Text.Xml.CoreWCF.Security`, keep host shared framework patched because `CoreWCF` / `IdentityModel` still use `System.Private.Xml`. | Verified via `MaxDepth`, `MaxAttributesPerElement`, `MaxExpandedCanonicalBytes`, `MaxAggregateWorkUnits`, and 16 MiB streaming C14N tests. |
| **`GHSA-cvvh-rhrc-wg4q`** | XML parser resource consumption | Mitigated in `System.Text.Xml` / `Cryptography` by `XmlSecurityPreflight` + `Utf8XmlReader` strict DTD refusal, finite depth/attribute/name/document quotas, and admission gating before DOM or crypto work. Under `CoreWCF.Security`, keep host shared runtime patched for `System.Private.Xml` consumers. | Verified by `SecurityPreflightBoundaryTests` and deterministic depth/attribute/UTF-8 rejection tests in `SecurityQualificationTests`. |
| **`GHSA-mmjf-rqrv-855v`** (`CVE-2026-50527`) | `System.Security.Cryptography.Xml` `EncryptedXml` recursion / `CipherReference` DoS | **Not invoked at runtime.** `System.Text.Xml.Cryptography` has zero dependency on `EncryptedXml`, uses iterative `Utf8XmlReader` with `MaxDepth` enforcement, and permanently rejects `xenc:CipherReference` and nested encrypted elements. | Verified by `XmlEncryptionTests` (nested/CipherReference rejection) and `SecurityQualificationTests`. |
| **`GHSA-23rf-6693-g89p`** (`CVE-2026-50648`) | `System.Security.Cryptography.Xml` resource-consumption DoS | **Not invoked at runtime.** Structurally bounded by `XmlSecurityLimits` defaults (`1 MiB` input, `64` depth, `64` attrs, `8` refs), `BoundedMemoryReplayCache` fail-closed saturation (`503`), and bounded disk spill (`SoapAttachmentSecurityProfile`). | Verified across boundary tests, 8-way concurrent replay race tests, and attachment spill/cleanup tests. |

---

## 5. Before / After Review Against `#681` Baseline (`.NET 11.0.1`)

| Workload / Stage | `#681` Platform Baseline | Qualified P16 Implementation | Measured Improvement | Source Evidence |
| --- | --- | --- | --- | --- |
| **Exc-C14N + SHA-256 (`clinical-16mb`, `16.63 MiB`)** | `397.7 ms` / **`674.2 MiB`** alloc / `514.1 MiB` peak heap (`XmlDsigExcC14NTransform`) | **`74.7 ms`** / **`3.07 KiB`** (`0 Gen0`) / `232.0 MiB` peak (`Utf8Canonicalizer`) | **5.33× faster / 224,702× less alloc** | [canonicalization-684-305.md](canonicalization-684-305.md) |
| **Enveloped Verify (`clinical-16mb`, `16.63 MiB`)** | `805.5 ms` / **`906.9 MiB`** alloc / `1,243 MiB` RSS (`XmlDocument` + `SignedXml`) | **`247.1 ms`** / **`78.5 MiB`** alloc / `691 MiB` RSS (`XmlEnvelopedSignature`) | **3.26× faster / 11.6× less alloc / 1.8× lower RSS** | [canonicalization-684-305.md](canonicalization-684-305.md) |
| **Enveloping `<ds:Object>` Verify (`4 KiB`)** | `1,043.5 µs` / `370.6 KiB` (`SignedXml`) | **`327.1 µs`** / **`50.7 KiB`** (`0 Gen0`) (`XmlStreamingSignature`) | **3.19× faster / 7.30× less alloc** | [streaming-signatures-685.md](streaming-signatures-685.md) |
| **Detached Binary Stream Verify (`1 MiB` → `16 MiB`)** | N/A (not 1-pass streaming in `SignedXml`) | **`7.80–7.87 ms`** (`>2.0 GiB/s`) / **`28.0 KiB`** (`0 Gen0`, `0 B` payload staged) | **Constant O(1) memory across 16× size growth** | [streaming-signatures-685.md](streaming-signatures-685.md) |
| **XML Encryption 1.1 (`4 KiB` / `1 MiB` AES-256-GCM)** | Platform `EncryptedXml` lacks native AES-GCM XML Enc 1.1 | **`141 µs` / `101.7 KiB`** (encrypt), **`650 µs` / `133.5 KiB`** (decrypt, `72%` RSA-OAEP), `0 Gen0` | **Bounded one-shot AEAD (~75 MiB/s enc / ~60 MiB/s dec at 1 MiB)** | [xml-encryption-686.md](xml-encryption-686.md) |
| **IHE XUA SAML 2.0 Validation (`7,055 B` SOAP 1.2)** | `1,354.5 µs` / **`491.5 KiB`** (`60 Gen0`) (`XmlDocument` + `SignedXml` + `Saml2` double-verify) | **`958.6 µs`** / **`135.2 KiB`** (`0 Gen0`) (`SingleVerify` default) | **1.41× faster / 3.64× less alloc / 0 Gen0** | [xua-corewcf-687.md](xua-corewcf-687.md) |
| **WS-Security SOAP 1.2 (`SignedOnly` / `SignThenEncrypt`)** | Not natively supported by CoreWCF + STX | `SignedOnly`: **`945.2 µs` / `223.6 KiB`** protect, **`753.7 µs` / `331.4 KiB`** validate (`0 Gen0`); `SignThenEncrypt`: **`1,135.5 µs` / `350.3 KiB`** protect, **`1,412.8 µs` / `453.3 KiB`** validate (`0 Gen0`); bidirectional Python interop | **Full SOAP 1.2 + XUA combined protection pre-dispatch** | [wssec-soap-688.md](wssec-soap-688.md) |
| **SwA 1.1.1 & MTOM/XOP Attachments (`2 MiB` streaming)** | Not natively supported by CoreWCF + STX | `mtom-2doc-2mb` disk-spill validate: **`3.87 ms` (`517 MiB/s`) / `528.6 KiB` (`0 Gen0`)**; `SignThenEncrypt` validate: **`8.37 ms` (`239 MiB/s`)**; `0` leaked temp files | **Constant bounded RAM with guaranteed holdback & cleanup** | [soap-attachments-689.md](soap-attachments-689.md) |
