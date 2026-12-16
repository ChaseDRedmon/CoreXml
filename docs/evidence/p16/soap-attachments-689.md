# P16.9 Evidence — Signed & Encrypted SOAP Attachments for SwA and MTOM/XOP (`#689`)

- **Issue:** `#689` (part of Milestone P16 / `#680`)
- **Packages:** `src/System.Text.Xml.Cryptography` (`AllowContentIdReferences`, `XmlDetachedResource.ForAttachmentContentId`) and `src/System.Text.Xml.CoreWCF.Security` (`SoapAttachmentSecurityProfile`, `SoapAttachmentProcessor`, `SoapAttachmentMiddleware`)
- **Evidence CSVs:** `artifacts/p16-689-attachments/stages-net10.csv`, `artifacts/p16-689-attachments/stages-net11.csv`
- **Host / Runtimes:** Linux x64 (24 CPUs), `.NET 10.0.8` and `.NET 11.0.1`, CoreWCF `1.9.2`

---

## 1. Two Distinct Attachment Security Models

| Aspect | OASIS WS-Security SwA Profile 1.1.1 (`SwaContentOnly` / `SwaComplete`) | W3C MTOM/XOP Binary-Optimized (`MtomXopBinaryOptimized`) |
|---|---|---|
| **Multipart Media Type** | `multipart/related; type="application/soap+xml"; start="<...>"; boundary="..."` | `multipart/related; type="application/xop+xml"; start="<...>"; boundary="..."; start-info="application/soap+xml"` |
| **Signed Representation** | **Content-Only:** `<ds:Reference URI="cid:...">` hashes decoded binary attachment octets directly (1-pass `IncrementalHash`, 0 transforms). **Complete:** hashes SwA 1.1.1 §5.3 canonicalized protected MIME headers (`Content-Description`, `Content-Disposition`, `Content-ID`, `Content-Type`) + `\r\n` + decoded content octets in a single streaming pass. | **Explicit Peer Agreement (ITI-43 / ITI-80):** `<s:Body>` (containing `<xdsb:Document id="..."><xop:Include href="cid:..."/></xdsb:Document>`) is signed via `#wsu:Id` Exc-C14N AND each attachment's raw binary octets are hashed directly via `<ds:Reference URI="cid:...">` — **no XOP-to-Base64 string reconstruction before signing or verification**. |
| **Encrypted Variant (`SignThenEncrypt`)** | Signs plaintext SOAP + plaintext attachments first, then encrypts each attachment with fresh 256-bit CEK (`AES-256-GCM`) wrapped via `RSA-OAEP-SHA256` (`MGF1-SHA256`), emitting raw binary `IV[12] \|\| CT \|\| TAG[16]` in the binary MIME part (`application/octet-stream`, `binary`) and `<xenc:EncryptedData Type="...#Attachment-Content-Only\|#Attachment-Complete">` + `<xenc:CipherReference URI="cid:...">` inside `<wsse:Security>`. | Same raw binary AES-256-GCM + RSA-OAEP-SHA256 attachment encryption (zero 33% Base64 wire bloat), with strict decrypt-and-authenticate-GCM-first before XMLDSig verification and `<xop:Include>` 1-to-1 document-ID bijection checks. |
| **Document ID Binding** | Application manifest inside signed `<s:Body>` binds CIDs to logical IDs. | Enforces exact 1-to-1 bijection between verified `<xop:Include href="cid:..."/>` elements inside verified `<s:Body>` and verified MIME parts, capturing enclosing `<Document id="...">` into `VerifiedSoapAttachment.DocumentId`. |
| **Logical-Infoset XOP-Reconstructed Signing** | N/A | **Explicitly excluded** from the zero-Base64 optimized profile because expanding multi-MiB attachments into Base64 XML text before Exc-C14N forces 33%+ expansion and defeats O(1) streaming binary hashing. |

---

## 2. CoreWCF Route Support Matrix & Explicit Exclusions

| CoreWCF Route / Binding | Supported (`#689`) | Integration & Notes |
|---|---|---|
| **`stock`** (`[XmlSerializerFormat]`) | Yes (`UseSystemTextXmlSoapAttachments` before `UseServiceModel`) | Middleware parses, decrypts, and verifies the non-seekable `multipart/related` stream in arbitrary part order (with full holdback), attaches `AuthenticatedSoapAttachmentsContext` + `AuthenticatedWsSecurityContext`, strips verified `<wsse:Security>`, and optionally reconstructs verified `<xop:Include>` payloads for CoreWCF `TextMessageEncodingBindingElement`. |
| **`reflection`** (`[UseSystemTextXml]`) | Yes | Identical pre-dispatch security boundary; operation verifies DTO bytes match `VerifiedSoapAttachment.PayloadSha256` via `TryGetAttachmentByDocumentId`. |
| **`generated`** (`[UseSystemTextXml(typeof(TContext))]`) | Yes (`TefcaXmlContext` ITI-80 verified E2E) | Zero security logic inside `System.Text.Xml.CoreWCF` formatter; apps read authenticated streams directly from `AuthenticatedSoapAttachmentsContext` when avoiding CoreWCF text reconstruction (`ReconstructXopForTextCoreWcf = false`). |
| **CoreWCF Native MTOM Encoder (`MtomMessageEncodingBindingElement`)** | Separate transport integration noted | CoreWCF `1.9.2` does not ship a full WCF `MtomMessageEncodingBindingElement` with WS-Security SwA/AES-GCM; pre-dispatch ASP.NET Core `SoapAttachmentMiddleware` provides the exact raw multipart intercept point required. |
| **Explicit Exclusions** | Fail-Closed | Non-`cid:` `CipherReference` / external URI fetch (`STX_ATT_EXTERNAL_CIPHER_REF`), `cid:` on non-attachment `XmlSignatureProfile` (`STX_SEC_CID_REQUIRES_ATTACHMENT_PROFILE`), unsupported transfer encodings (e.g., `quoted-printable` -> `STX_ATT_UNSUPPORTED_TRANSFER_ENCODING`), duplicate/missing `Content-ID`, swapped bytes, unreferenced extra MIME parts, late truncation, AES-CBC / SHA-1 / RSA v1.5, encrypt-then-sign. |

---

## 3. Benchmarks — Small & Large Attachments, Staging, and Zero-Base64 Proof (`stages-net10.csv` & `stages-net11.csv`)

Two-document synthetic MTOM/XOP packages (reversed MIME part order, 7 XMLDSig references: `wsu:Timestamp`, `s:Body`, `a:Action`, `a:To`, `a:MessageID`, `cid:doc-1`, `cid:doc-2`):

| Workload & Stage | Wire B | `.NET 10.0.8` Mean µs | `.NET 10.0.8` Alloc / Op | `.NET 10.0.8` Peak Managed | `.NET 11.0.1` Mean µs | `.NET 11.0.1` Alloc / Op | `.NET 11.0.1` Gen0 / 1k | Throughput (`.NET 11`) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `mtom-2doc-12k-signed` (`protect`) | `17,658` | `752.7` | `173.5 KiB` | `21.3 MiB` | **`681.9`** | **`173.4 KiB`** | `0.0` | `~1,467 msg/s` |
| `mtom-2doc-12k-signed` (`validate`) | `17,658` | `714.6` | `336.0 KiB` | `26.8 MiB` | **`581.4`** | **`335.8 KiB`** | `0.0` | `~1,720 msg/s` |
| `mtom-2doc-12k-sign-then-encrypt` (`protect`) | `20,244` | `908.4` | `258.8 KiB` | `24.2 MiB` | **`894.2`** | **`258.8 KiB`** | `0.0` | `~1,118 msg/s` |
| `mtom-2doc-12k-sign-then-encrypt` (`validate`) | `20,244` | `1,650.2` | `389.2 KiB` | `28.7 MiB` | **`1,557.7`** | **`389.0 KiB`** | `0.0` | `~642 msg/s` |
| `mtom-2doc-2mb-signed-inmem` (`validate`, 2 MiB bin) | `2,102,668` | `4,441.9` | `6.25 MiB` | `84.5 MiB` | **`4,182.2`** | `6.25 MiB` | `100.0` | **`478 MiB/s`** |
| **`mtom-2doc-2mb-signed-diskspill` (`validate`, 2 MiB bin, 256 KiB spill)** | `2,102,668` | **`3,731.9`** | **`528.7 KiB`** | **`32.8 MiB`** | **`3,869.1`** | **`528.6 KiB`** | **`0.0`** | **`517 MiB/s`** |
| `mtom-2doc-2mb-sign-then-encrypt-inmem` (`protect`, 2 MiB bin) | `2,105,254` | `6,115.2` | `10.19 MiB` | `125.0 MiB` | **`6,125.7`** | `10.19 MiB` | `100.0` | **`327 MiB/s`** |
| `mtom-2doc-2mb-sign-then-encrypt-inmem` (`validate`, 2 MiB bin) | `2,105,254` | `8,848.1` | `16.27 MiB` | `105.5 MiB` | **`8,373.5`** | `16.27 MiB` | `200.0` | **`239 MiB/s`** |
| *Control (`#685`):* `detached-base64-1mb` (`verify`, 1 MiB Base64 only) | `1,434,896` | `7,271.8` | `28.8 KiB` | `16.4 MiB` | `4,775.8` | `28.7 KiB` | `0.0` | `209 MiB/s` |
| *Control (`#686`):* `xmlenc-element-1mb` (`decrypt`, 1 MiB inline Base64 XML) | `1,448,109` | `16,748.6` | `25.45 MiB` | `172.8 MiB` | `15,669.8` | `25.45 MiB` | `200.0` | `64 MiB/s` |

**Zero-Base64 Proof & Resource Bounds:**
- On the 2 MiB binary attachment path (`mtom-2doc-2mb-signed-diskspill`), wire overhead is only **`5.5 KiB`** total (`2,102,668 B` for `2,097,152 B` raw binary + full SOAP 1.2 envelope + RSA-SHA256 XMLDSig + MIME headers) vs. `~700 KiB` of `+33%` Base64 bloat on XML-inline transport.
- Managed heap allocation for validating `2 MiB` of disk-spilled binary attachments is only **`528.6 KiB`** (**`0.0 Gen0`**, **`517 MiB/s`** on `.NET 11.0.1` / **`537 MiB/s`** on `.NET 10.0.8`), proving **zero Base64 string round-trip** on the binary attachment path.
- Encrypted 2 MiB binary attachment validation (`SignThenEncrypt`, 2× RSA-OAEP-SHA256 + 2× AES-256-GCM + 7-ref XMLDSig) runs at **`239 MiB/s`** on `.NET 11.0.1` — **`3.7×` faster per MiB** and **`3.1×` lower allocation per MiB** than inline Base64 XML Encryption (`xmlenc-element-1mb`).

---

## 4. Verification Summary

- `tests/System.Text.Xml.CoreWCF.Security.Tests`: **`20/20`** test cases per TFM (**`40/40`** total across `net10.0` and `net11.0`, `0` warnings):
  - `SoapAttachmentSecurityTests`: two-document SwA content-only, SwA complete, and MTOM/XOP binary-optimized signed & encrypted round-trips with normal, reversed, and attachments-before-root MIME ordering over non-seekable chunked streams and `binary`/`8bit`/`base64` transfer encodings; real Kestrel + CoreWCF `stock`, `reflection`, and `generated` two-document ITI-80 E2E (plus tampered attachment `401` with `0` dispatches); full negative & cleanup matrix (disk spill + dispose cleanup, swapped bytes, duplicate/missing `Content-ID`, altered protected MIME header, flipped AES-GCM tag holdback, late truncation holdback, `MaxParts` & `MaxDecodedBytesPerPart` over-budget, mid-stream cancellation cleanup, external `CipherReference` rejection, and `cid:` gate on non-attachment profiles — all verified with `0` leaked staging files).
- Full regression suites (`System.Text.Xml.Cryptography.Tests`, `System.Text.Xml.CoreWCF.Security.Tests`, `System.Text.Xml.CoreWCF.Tests`) and clean `--no-incremental` Release builds of both `System.Text.Xml.slnx` and `System.Text.Xml.CoreWCF.slnx` verified with `0` warnings.
