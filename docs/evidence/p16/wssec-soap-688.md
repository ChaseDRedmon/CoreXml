# P16.8 Evidence — WS-Security 1.1.1 SOAP 1.2 Message Signatures & Encryption (`#688`)

- **Issue:** `#688` (part of Milestone P16 / `#680`)
- **Package:** `src/System.Text.Xml.CoreWCF.Security` (multi-targeting `net10.0;net11.0`, `runtime-async=on` on `net11.0`; registered in `System.Text.Xml.CoreWCF.slnx`)
- **Evidence CSVs:** `artifacts/p16-688-wssec/stages-net10.csv`, `artifacts/p16-688-wssec/stages-net11.csv`
- **Host / Runtimes:** Linux x64 (24 CPUs), `.NET 10.0.8` and `.NET 11.0.1`, CoreWCF `1.9.2`, `Microsoft.IdentityModel.Tokens.Saml 8.25.0`, Python peer (`signxml 5.4.0`, `lxml 6.2.1`, `cryptography 51.0.1`)

---

## 1. CoreWCF 1.9.2 Security Binding Inventory & Intercept Boundary

| Component / Layer | CoreWCF 1.9.2 Built-In Behavior | Suitability for P16.8 (`#688`) |
|---|---|---|
| `TextMessageEncodingBindingElement(Soap12WSAddressing10, UTF8)` | Parses incoming HTTP body into a normalized `CoreWCF.Channels.Message` before `IDispatchMessageInspector` or `IDispatchMessageFormatter` runs. | Strips wire whitespace, attribute ordering, and unused prefix declarations needed for Exclusive C14N / XMLDSig; cannot inspect raw encrypted `<s:Body>` prior to CoreWCF XML decoding. |
| CoreWCF built-in `WSHttpBinding` / `CustomBinding` message security | Relies on legacy WCF `SecurityBindingElement` / `XmlDictionaryReader` security stacks; does not expose bounded UTF-8 `XmlSecurityPreflight`, modern XML Encryption 1.1 AES-256-GCM + RSA-OAEP-SHA256 (`#686`), or combined `#687` XUA + `#688` multi-ref verification with `SingleVerify` parity. | Insufficient for modern AES-GCM / RSA-OAEP-SHA256 and strict fail-closed preflight/order enforcement. |
| **Chosen Adapter:** `WsSecuritySoapMiddleware` (`app.UseSystemTextXmlWsSecurity(...)`) | Registered in ASP.NET Core pipeline **before** `app.UseServiceModel(...)`. Operates on exact bounded UTF-8 wire bytes for inbound requests and buffers bounded CoreWCF SOAP 1.2 responses/faults via `IHttpResponseBodyFeature`. | Preserves exact wire bytes for XMLDSig C14N, authenticates AES-256-GCM before any plaintext XML is parsed, strips already-verified `wsse:Security` cleanly before CoreWCF dispatch (optional), and keeps authorization completely outside `System.Text.Xml.CoreWCF` operation formatters (`stock`, `reflection`, `generated`). |

---

## 2. Support Matrix & Explicit Exclusions

| Dimension | Supported (`#688`) | Explicitly Excluded (Fail-Closed) |
|---|---|---|
| **SOAP Version** | **SOAP 1.2** (`http://www.w3.org/2003/05/soap-envelope`) + **WS-Addressing 1.0** (`http://www.w3.org/2005/08/addressing`) | **SOAP 1.1** (`http://schemas.xmlsoap.org/soap/envelope/`) — evaluated separately and rejected explicitly with `STX_WSSEC_SOAP11_UNSUPPORTED`. |
| **CoreWCF Bindings** | `CustomBinding(TextMessageEncodingBindingElement(MessageVersion.Soap12WSAddressing10, UTF8), HttpTransportBindingElement)` over HTTP/HTTPS (Kestrel) | `BasicHttpBinding` (SOAP 1.1), `NetTcpBinding`, `WSHttpBinding` built-in message security negotiation, duplex/sessionful bindings. |
| **Token & Key Types** | X.509 RSA >= 2048-bit (`RSA-SHA256` + `SHA-256` + Exc-C14N; `RSA-OAEP-SHA256` MGF1-SHA256 + `AES-256-GCM`), explicit `IXmlSignerTrustPolicy` and `IXmlDecryptionKeyResolver`; optional combined IHE XUA SAML 2.0 bearer assertion (`XuaSamlAssertionValidator`) | SHA-1, RSA PKCS#1 v1.5 key transport, AES-CBC, 3DES, HMAC/symmetric shared keys, Kerberos, WS-Trust / IssuedToken, WS-SecureConversation, WS-Policy auto-negotiation, username tokens. |
| **Protection Modes & Order** | `SignedOnly` (`wsu:Timestamp`, `s:Body`, required `a:*` headers); `SignThenEncrypt` (sign plaintext first, encrypt `s:Body` `#Content` second; receiver strictly decrypts & authenticates AES-GCM before parsing or verifying signature over plaintext) | Encrypt-then-sign (`STX_SEC_REFERENCE_DIGEST_MISMATCH` / `STX_WSSEC_UNSUPPORTED_PROTECTION_ORDER`), plaintext downgrade to encrypted route (`STX_WSSEC_ENCRYPTION_REQUIRED`), unexpected encryption on signed-only route (`STX_WSSEC_UNEXPECTED_ENCRYPTION`), nested/residual encryption (`STX_WSSEC_RESIDUAL_ENCRYPTION`). |
| **Covered Parts** | `wsu:Timestamp` (`Created`/`Expires`, max lifetime & skew), single effective `s:Body`, required `a:Action` (+ HTTP `Content-Type` `action` parity), `a:To`, `a:MessageID` (atomic replay), `a:RelatesTo` (replies/faults) | Partial/unsigned bodies, multiple `s:Body` or `wsse:Security` headers, duplicate `wsu:Id`, header-only signatures without body coverage. |
| **CoreWCF Dispatch Routes** | **`stock`** (`[XmlSerializerFormat]`), **`reflection`** (`[UseSystemTextXml]`), **`generated`** (`[UseSystemTextXml(typeof(TContext))]`), bidirectional requests, replies, and SOAP 1.2 `<s:Fault>` responses | Security/authorization logic inside `IDispatchMessageFormatter` (explicitly kept out of formatters; apps read `HttpContext.Features.Get<AuthenticatedWsSecurityContext>()` / `HttpContext.User`). |
| **Combined XUA + Body Protection** | Verified `<saml:Assertion>` (`#687`) + verified `<wsse:Security>/<ds:Signature>` (`#688`) in the same envelope (`AuthenticatedWsSecurityContext.SoapBodyIsProtected == true`, `XuaContext != null`) | Accepting an intact SAML assertion alone when body protection is required — tampered `<s:Body>` under an intact signed SAML assertion is rejected with `0` dispatches. |

---

## 3. Independent Peer Interoperability Record

- **Peer Stack:** Python `3.13` with `signxml 5.4.0`, `lxml 6.2.1`, and `cryptography 51.0.1` (`WsSecuritySoapEndToEndTests.IndependentPeerInterop_PythonSignXmlAndCryptography_Bidirectional`).
- **Direction 1 (STX → Python):**
  - `SignedOnly`: STX-protected SOAP 1.2 envelope (5 `wsu:Id` references) verified by `signxml.XMLVerifier`.
  - `SignThenEncrypt`: STX-protected SOAP 1.2 envelope unwrapped with `cryptography` RSA-OAEP-SHA256, authenticated/decrypted with `AESGCM`, spliced into `<s:Body>`, and verified across all 5 `wsu:Id` references by `signxml.XMLVerifier`.
- **Direction 2 (Python → STX):**
  - `SignedOnly`: Python `signxml.XMLSigner` SOAP 1.2 envelope (no `wsu:Id` on `<wsse:Security>`) validated by `WsSecuritySoapProtector.ValidateAsync`.
  - `SignThenEncrypt`: Python `signxml` + `cryptography` RSA-OAEP-SHA256 / AES-256-GCM `#Content` envelope decrypted, verified, and authenticated by `WsSecuritySoapProtector.ValidateAsync`.

---

## 4. Performance Benchmarks vs. `#681` Baseline (`stages-net10.csv` & `stages-net11.csv`)

Synthetic ITI-55 SOAP 1.2 envelope (`SignedOnly`: `6,648 B` wire, 5 `wsu:Id` references; `SignThenEncrypt`: `9,776 B` wire, 5 `wsu:Id` references + XML Encryption 1.1 AES-256-GCM + RSA-OAEP-SHA256):

| Benchmark Stage | Wire B | `.NET 10.0.8` Mean µs | `.NET 10.0.8` p50 / p95 µs | `.NET 10.0.8` Alloc / Op | `.NET 11.0.1` Mean µs | `.NET 11.0.1` p50 / p95 µs | `.NET 11.0.1` Alloc / Op | Gen0 / 1k |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `#681` platform `XmlDocument` + `SignedXml` (1-ref body only, no WS-A/TS/replay) | `4,988` | `828.6` | `794.7 / 977.7` | `340.6 KiB` (`348,772 B`) | `844.0` | `781.6 / 1,130.2` | `340.5 KiB` (`348,660 B`) | `0.0` |
| `#681` legacy `#574` XUA double-verify (`XmlDocument` + `SignedXml` + `Saml2`) | `7,055` | `1,444.0` | `1,348.7 / 1,726.9` | `491.8 KiB` (`503,584 B`) | `1,597.2` | `1,401.7 / 2,517.3` | `491.5 KiB` (`503,346 B`) | `60–80` (40 Gen1, 20 Gen2) |
| **`stx-wssec-protect` (`SignedOnly`, 5 refs)** | `6,648` | **`852.1`** | `834.4 / 930.0` | **`223.6 KiB`** (`229,011 B`) | **`945.2`** | `875.3 / 1,233.5` | **`223.6 KiB`** (`229,011 B`) | **`0.0`** |
| **`stx-wssec-validate` (`SignedOnly`, 5 refs + policy + replay)** | `6,648` | **`688.4`** | `662.9 / 790.1` | **`331.4 KiB`** (`339,325 B`) | **`753.7`** | `685.0 / 1,102.6` | **`331.4 KiB`** (`339,309 B`) | **`0.0`** |
| **`stx-wssec-protect` (`SignThenEncrypt`, 5 refs + AES-256-GCM + RSA-OAEP)** | `9,776` | **`1,191.8`** | `1,104.4 / 1,636.4` | **`350.3 KiB`** (`358,693 B`) | **`1,135.5`** | `1,098.2 / 1,326.0` | **`350.3 KiB`** (`358,693 B`) | **`0.0`** |
| **`stx-wssec-validate` (`SignThenEncrypt`, decrypt-first + 5 refs + policy + replay)** | `9,776` | **`1,342.4`** | `1,306.4 / 1,557.7` | **`453.3 KiB`** (`464,170 B`) | **`1,412.8`** | `1,343.3 / 1,678.8` | **`453.3 KiB`** (`464,162 B`) | **`0.0`** |

**Key Observations:**
- Full 5-reference WS-Security SOAP 1.2 validation (`stx-wssec-validate`, `SignedOnly`) runs at **`~1,452 msg/s` single-core on `.NET 10.0.8`** (`688.4 µs`, `0.0 Gen0`) — **`1.20×` faster** than platform `XmlDocument + SignedXml` on a 1-reference body (`828.6 µs`) while verifying 5× as many references plus full SOAP 1.2 structure, timestamp freshness, routing headers, and atomic replay.
- Full `SignThenEncrypt` validation (RSA-OAEP-SHA256 unwrap + AES-256-GCM authenticate/decrypt + 5-ref XMLDSig + timestamp/routing/replay policy) completes in **`1,342.4 µs`** on `.NET 10.0.8` (`~745 msg/s` single-core) and **`1,412.8 µs`** on `.NET 11.0.1`, with **`0.0` GC collections** across all runs.

---

## 5. Verification Summary

- `tests/System.Text.Xml.CoreWCF.Security.Tests`: **`10/10`** test cases per TFM (**`20/20`** total across `net10.0` and `net11.0`, `0` warnings):
  - `WsSecuritySoapEndToEndTests`: bidirectional `SignedOnly` and `SignThenEncrypt` across `stock`, `reflection`, and `generated` CoreWCF endpoints (including protected SOAP 1.2 faults); combined XUA + WS-Security proving tampered `<s:Body>` under an intact signed SAML assertion is rejected before dispatch; full 17-case negative & hardening matrix (missing ref, duplicate `wsu:Id`, altered `a:To`, HTTP `Content-Type` action smuggling including duplicate/empty/malformed headers, stale/future timestamp, untrusted signer, unexpected encryption, SOAP 1.1, missing `mustUnderstand`/wrong `role`, plaintext downgrade, wrong decryption key, flipped AES-GCM tag, encrypt-then-sign order, 8-way concurrent replay race, exact `MaxAttributesPerElement` boundary, colliding `xmlns:wsu` prefix fallback, and `Utf8Canonicalizer` + `XmlTargetSelector.ForElement` uniqueness); bidirectional Python `signxml 5.4.0` + `cryptography 51.0.1` interop.
  - `XuaCoreWcfEndToEndTests`: all `#687` tests intact.
- Regression suites (`System.Text.Xml.Cryptography.Tests`, `System.Text.Xml.CoreWCF.Tests`) and clean `--no-incremental` Release builds of both `System.Text.Xml.slnx` and `System.Text.Xml.CoreWCF.slnx` verified with `0` warnings.
