# P16.10 Scope Decision & Evaluation: XAdES Baseline Document Signatures (`#690`)

- **Milestone / Issue:** P16 (`#680` / `#690`)
- **Normative Baseline:** ETSI EN 319 132-1 V1.3.1 (July 2024 — *XAdES digital signatures; Part 1: Building blocks and XAdES baseline signatures*, latest published edition) layered over W3C XMLDSig 1.1 (`http://www.w3.org/2000/09/xmldsig#`)
- **Offline Interop Oracle:** Python `3.13.14` (`signxml 5.4.0` `XAdESSigner` / `XAdESVerifier`, `lxml 6.2.1`, `cryptography 51.0.1`) using synthetic ephemeral RSA-2048 keys/certificates; **zero online validation services contacted**.
- **Decision:** **DEFER** a dedicated public XAdES API in `System.Text.Xml.Cryptography` until a named partner or regulatory document workflow requires XAdES-B-B (or higher). Keep ordinary SAML 2.0, WS-Security, and SwA/MTOM XMLDSig signatures free of XAdES types and dependencies.

---

## 1. ETSI EN 319 132-1 V1.3.1 Baseline Profile Matrix

| Profile | Normative Scope | Additional Structures Beyond XMLDSig (`#683`/`#685`) | External Infrastructure / Policy Dependencies | Suitability Inside `System.Text.Xml.Cryptography` |
| --- | --- | --- | --- | --- |
| **XAdES-B-B** *(Basic)* | Short-term signature with bound signing certificate digest, claimed signing time, and optional `DataObjectFormat` | `<ds:Object><xades:QualifyingProperties Target="#SigId">` containing `<xades:SignedProperties Id="...">` (`SigningTime`, `SigningCertificateV2`, optional `SignedDataObjectProperties`) referenced by a second `<ds:Reference URI="#..." Type="http://uri.etsi.org/01903#SignedProperties">` | Caller-supplied certificate trust policy; **no** TSA, OCSP, CRL, or trust-list fetching required | **Feasible as a narrow future opt-in profile** (~200–350 LOC layered cleanly on `Utf8Canonicalizer` + `XmlStreamingSignature`) once a named workflow requires it |
| **XAdES-B-T** *(Timestamp)* | Proves signature existed before a trusted time | Unsigned `<xades:SignatureTimeStamp>` wrapping RFC 3161 CMS `TimeStampToken` | RFC 3161 TSA client/verification, TSA trust anchor policy, CMS/ASN.1 parsing (`System.Security.Cryptography.Pkcs`) | Out of scope for zero-dependency `System.Text.Xml.Cryptography`; belongs in an external trust/TSA layer or dedicated package |
| **XAdES-B-LT** *(Long-Term Validation Material)* | Embeds full certificate chain and revocation data for offline verification after cert expiry | `<xades:CertificateValues>`, `<xades:RevocationValues>` (OCSP responses + CRLs), plus V1.3.1 validation-data container | OCSP/CRL responders, point-in-time path building (`ETSI EN 319 102-1`), EU Trusted List (LOTL/TL) policy | **Delegate** to dedicated ETSI/eIDAS validation stack (e.g. EU DSS) |
| **XAdES-B-LTA** *(Long-Term Archival)* | Periodic archival re-timestamping (`ArchiveTimeStamp`) covering signature + validation material | `<xades:ArchiveTimeStamp>` (v1.4.1) + canonical hash over signature & unsigned validation objects | Ongoing archival TSA renewal service & cryptographic agility policy | **Delegate** to dedicated preservation/eIDAS stack |

### Key ETSI EN 319 132-1 V1.3.1 Changes Noted
- V1.3.1 (July 2024) standardizes a general unsigned validation-data container (`TimeStampValidationData` / validation material for any signature or timestamp token) and keeps `SigningCertificateV2` mandatory for modern SHA-256+ certificate digests (superseding legacy `SigningCertificate`).
- **Critical Semantic Distinction:** `<xades:SigningTime>` inside `SignedSignatureProperties` is strictly a **signer-claimed timestamp** (untrusted local clock). It MUST NEVER be reported as an independently verified timestamp; only an RFC 3161 `<xades:SignatureTimeStamp>` verified against a trusted TSA anchor establishes independent time evidence.

---

## 2. XAdES-B-B Structural & Verification Delta Relative to `#685`

A verified XAdES-B-B signature requires 5 checks beyond ordinary multi-reference XMLDSig (`#685`):
1. **`Signature/@Id` & `QualifyingProperties/@Target` binding:** `<ds:Signature>` must carry a non-empty `Id`, and `<xades:QualifyingProperties>` must set `Target="#{Signature/@Id}"` (rejecting detached/misbound qualifying properties).
2. **`SignedProperties` typed `<ds:Reference>`:** `<ds:SignedInfo>` must include an exact reference with `URI="#{SignedProperties/@Id}"` and `Type="http://uri.etsi.org/01903#SignedProperties"` using an allowed C14N transform (`REC-xml-c14n-20010315` or `xml-exc-c14n#`) and SHA-256+ digest. *(Interoperability note observed live against `signxml 5.4.0`: `XAdESSigner()` defaults to **Canonical XML 1.1** `http://www.w3.org/2006/12/xml-c14n11` per ETSI EN 319 132-1, which `Utf8Canonicalizer` explicitly rejects fail-closed per `#684`/`#305`. Configuring `CanonicalizationMethod.CANONICAL_XML_1_0` yields full offline parity between `signxml 5.4.0` and `Utf8Canonicalizer`; any future XAdES product profile must explicitly confirm whether target peers require C14N 1.1.)*
3. **`SigningCertificateV2` digest binding:** `xades:SigningCertificateV2/xades:Cert/xades:CertDigest/ds:DigestValue` must match the SHA-256/384/512 digest of the exact trusted X.509 certificate used to verify `<ds:SignatureValue>`.
4. **`DataObjectFormat/@ObjectReference` binding (when present):** Must match the `Id` attribute of the covered payload `<ds:Reference>`.
5. **Fail-closed on higher-level unsigned claims:** When verifying strictly as XAdES-B-B, the presence of `<xades:SignatureTimeStamp>` or `<xades:ArchiveTimeStamp>` must be explicitly rejected or reported as unverified/unsupported rather than silently accepted as trusted B-T/B-LTA evidence.

---

## 3. Maintained Implementation Evaluation (Offline Analysis)

| Implementation | Ecosystem / License | XAdES Coverage | Platform & Dependency Cost | Assessment |
| --- | --- | --- | --- | --- |
| **Python `signxml 5.4.0` (`signxml.xades`)** | Python / Apache-2.0 (`lxml` + `cryptography`) | XAdES-B-B (`XAdESSigner` / `XAdESVerifier`) | Local offline CLI/Python oracle; zero .NET runtime cost; tracks upstream `libxml2`/`cryptography` servicing; DOM-tree (`lxml`) memory scales with full XML tree | **Selected offline interop oracle** for synthetic B-B positive & negative verification in `XadesBaselineEvaluationTests` |
| **European Commission DSS (`eu.europa.esig.dss`)** | Java / LGPL-2.1 | Full B-B, B-T, B-LT, B-LTA + ETSI EN 319 102-1 + EU Trusted Lists | Separate JVM service / heavy dependency tree; requires external policy XML, LOTL/TL servicing, and JVM heap sizing for DOM + PDF/XML validation | Gold-standard reference for organizations requiring eIDAS QES/AdES-LTA compliance; unsuitable as an embedded .NET library dependency |
| **BCL `SignedXml` (`System.Security.Cryptography.Xml`)** | .NET / MIT | XMLDSig only (no native XAdES support; requires custom `GetIdElement` override for `SignedProperties` inside `<ds:Object>`) | `XmlDocument` DOM overhead (`54×` wire alloc on large docs per `#681`); not NativeAOT-friendly | Not a viable base for XAdES |

---

## 4. Offline Positive Fixture & 4-Case Rejection Matrix (`XadesBaselineEvaluationTests`)

Implemented and verified offline in `tests/System.Text.Xml.Cryptography.Tests/XadesBaselineEvaluationTests.cs` (`net10.0` & `net11.0`, synthetic RSA-2048 keys, zero network access):

| Case | Input / Mutation | Python `signxml 5.4.0` (`XAdESVerifier`) | STX Offline B-B Evaluator (`Utf8Canonicalizer` + `XmlDocument` + `RSA`) | Result |
| --- | --- | --- | --- | --- |
| **Positive B-B Fixture** | Synthetic `<ClinicalDocument Id="doc-1">` signed by `XAdESSigner` (`REC-xml-c14n-20010315`, `SigningTime`, `SigningCertificateV2`, `DataObjectFormat`) | **PASS** (`OK`) | **PASS** (`XADES_BB_OK`, `HasVerifiedTimestamp == false`, `ClaimedSigningTime` reported separately) | **Verified** |
| **Neg 1 — Altered `SignedProperties`** | Mutated `<xades:SigningTime>` value inside signed XML | **REJECT** (`ERR:InvalidDigest`) | **REJECT** (`XADES_SIGNED_PROPERTIES_DIGEST_MISMATCH`) | **Verified** |
| **Neg 2 — Certificate Mismatch** | Verified against a second synthetic certificate whose DER SHA-256 disagrees with `SigningCertificateV2` | **REJECT** (wrong cert) | **REJECT** (`XADES_SIGNING_CERT_DIGEST_MISMATCH`) | **Verified** |
| **Neg 3 — Missing / Misbound `SignedProperties` Reference** | (a) Replaced `Type="http://uri.etsi.org/01903#SignedProperties"`; (b) Mutated `QualifyingProperties/@Target` to `#WrongSignatureId` | (a) **REJECT**; (b) checked by STX evaluator | **REJECT** (`XADES_MISSING_SIGNED_PROPERTIES_REFERENCE` / `XADES_TARGET_BINDING_MISMATCH`) | **Verified** |
| **Neg 4 — Unsupported Timestamp Evidence** | Injected `<xades:UnsignedProperties><xades:UnsignedSignatureProperties><xades:SignatureTimeStamp>` into B-B document | N/A (B-B verifier ignores unsigned timestamp) | **REJECT** (`XADES_UNSUPPORTED_TIMESTAMP_EVIDENCE`) | **Verified** |
| **Control — Ordinary SAML / Enveloped XMLDSig** | `XmlEnvelopedSignature.Sign` / `Verify` over `<Assertion ID="id-saml-1">` | N/A | **PASS** with zero `QualifyingProperties` or XAdES types | **Verified** |

---

## 5. Truthful API Reporting Boundary & Reasoned Deferral Decision

### What a Future XAdES-B-B API Can (and Cannot) Truthfully Report
- **Can report:** Cryptographic validity of `<ds:SignatureValue>` and all `<ds:Reference>` digests, structural compliance with ETSI EN 319 132-1 V1.3.1 XAdES-B-B (`QualifyingProperties/@Target`, `SignedProperties` reference type, `SigningCertificateV2` digest match), the caller-evaluated `XmlVerifiedSigner`, and the **signer-claimed** `SigningTime` (explicitly labeled as unverified clock data).
- **Cannot claim:** Legal validity, Qualified Electronic Signature (QES) status, eIDAS / EU Trusted List compliance, regulatory acceptance, or independent timestamp/revocation validity (all of which depend on external legal/trust-list policy and B-T/B-LT/B-LTA infrastructure).

### Decision: **DEFER** Dedicated Public XAdES API
1. **Rationale:** Current target healthcare/interoperability workflows in this repository (IHE XUA SAML 2.0, TEFCA/Carequality WS-Security 1.1.1, SwA/MTOM SOAP attachments, C-CDA/FHIR XML) use standard XMLDSig 1.1 rather than ETSI XAdES. Shipping a partial XAdES API before a real partner contract exists risks API churn and false impressions of eIDAS/legal-signature coverage.
2. **Concrete Reopen Triggers:**
   - A named partner or European eHealth / e-invoicing (UBL/Peppol/eIDAS) consumer explicitly requires **XAdES-B-B** generation or verification in .NET, **or**
   - A downstream workflow requires `SignedProperties` + `SigningCertificateV2` binding inside `System.Text.Xml.Cryptography`.
3. **Estimated Follow-Up Scope & Cost (if triggered):**
   - **Scope:** Narrow opt-in `XadesBaselineSignature` helper (`XAdES-B-B` only, explicitly rejecting B-T/B-LT/B-LTA unless delegated), layered over `Utf8Canonicalizer` and `XmlStreamingSignature` (~300 LOC, zero new NuGet dependencies, NativeAOT-compatible).
   - **Performance Cost:** +1 extra small `<xades:SignedProperties>` Exc-C14N + SHA-256 pass (`~500 B` canonical XML, `< 30 µs` / `< 4 KiB` alloc overhead on top of `#685` multi-reference XMLDSig).
   - **Test Gate:** Bidirectional offline interop against `signxml.xades` + ETSI EN 319 132-1 V1.3.1 negative matrix + NativeAOT consumer verification.
