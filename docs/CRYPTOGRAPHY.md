# XML Cryptography & Message Security Guide

`System.Text.Xml` ships XML security in two optional companion packages so core XML serialization stays dependency-free and SOAP/CoreWCF security stays strictly opt-in:

| Package | Runtime Dependencies | NativeAOT / Trim Status | Use For |
| --- | --- | --- | --- |
| **`System.Text.Xml.Cryptography`** | `System.Text.Xml` only (**zero** `System.Security.Cryptography.Xml`, CoreWCF, or IdentityModel dependencies) | Verified `PublishAot=true` (`0` trim/ILC warnings) with source-generated `XmlSerializerContext` on tested contracts (`net10.0`, `net11.0`). No general AOT claim for reflection-based `XmlSerializer` overloads. | Streaming UTF-8 Exc-C14N / C14N 1.0 (`Utf8Canonicalizer`), bounded preflight (`XmlSecurityPreflight`), enveloped/enveloping/detached/multi-reference XMLDSig (`XmlEnvelopedSignature`, `XmlStreamingSignature`), XML Encryption 1.1 AES-GCM + RSA-OAEP-SHA256 (`XmlEncryption`). |
| **`System.Text.Xml.CoreWCF.Security`** | `System.Text.Xml`, `System.Text.Xml.Cryptography`, `System.Text.Xml.CoreWCF`, `Microsoft.IdentityModel.Tokens.Saml`, `Microsoft.Bcl.Cryptography` | **Not NativeAOT-compatible** (CoreWCF & IdentityModel rely on dynamic/reflection dispatch). Supported on framework-dependent and self-contained CoreCLR (`net10.0`, `net11.0`). | Pre-dispatch ASP.NET Core middleware for IHE XUA SAML 2.0 (`XuaSoapSecurityMiddleware`), WS-Security 1.1.1 SOAP 1.2 signatures & encryption (`WsSecuritySoapMiddleware`), and SwA 1.1.1 / MTOM-XOP attachment security (`SoapAttachmentMiddleware`). |

---

## Supported Security Profiles & Explicit Non-Goals

- **Canonicalization:** Exclusive XML C14N 1.0 (with and without comments, plus `InclusiveNamespaces PrefixList`) and Inclusive C14N 1.0 (without comments). **Canonical XML 1.1 is explicitly unsupported** and fails closed (`XmlSecurityFailureKind.UnsupportedAlgorithm`).
- **XMLDSig 1.1:** RSA-SHA256/384/512 (`>= 2048`-bit minimum key size); SHA-256/384/512 digests; enveloped, enveloping (`<ds:Object>` XML & Base64), detached (binary, Base64, canonicalized XML), and bounded multi-reference layouts. ECDSA-SHA256/384/512 is currently recognized in algorithm/trust-policy metadata only (not enabled for `XmlEnvelopedSignature` / `XmlStreamingSignature` signing or verification). Legacy SHA-1, MD5, XPath, XSLT, external `http://`/`file://` URIs, DTDs, and entity expansion are **permanently rejected**.
- **XML Encryption 1.1:** Authenticated `AES-256-GCM` / `AES-128-GCM` (`#Element` and `#Content` modes) with `RSA-OAEP` (`SHA-256` + `MGF1-SHA256`). Legacy `AES-CBC` and `RSAES-PKCS1-v1_5` are **permanently rejected**. Encryption alone provides confidentiality and ciphertext integrity — pair with XMLDSig (`SignThenEncrypt`) when sender authenticity is required.
- **SOAP / Healthcare Middleware (`System.Text.Xml.CoreWCF.Security`):** Runs **before `UseServiceModel()`** so untrusted, replayed, oversized, or tampered SOAP 1.2 envelopes are rejected with a privacy-safe SOAP 1.2 Fault before CoreWCF dispatch.
  - **XUA alone does not protect `<s:Body>`:** `AuthenticatedXuaContext.SoapBodyIsProtected` is `false` unless combined with `WsSecuritySoapProfile` (`#688`).
  - **SwA / MTOM attachments (`#689`):** Content-ID (`cid:`) references are disabled in general XMLDSig and enabled only through `SoapAttachmentSecurityProfile` / `AllowContentIdReferences = true`.
- **Post-Quantum (`ML-DSA`, `ML-KEM`) and XAdES:** Draft PQ XML URI bindings (`draft-eastlake-rfc9231bis-xmlsec-uris-11`) and XAdES baseline profiles are **disabled / not shipped in stable defaults** pending peer and standards convergence (tracked under GitHub issues `#690` and `#692`–`#694`).

---

## Safe Consumption Pattern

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
2. **Pin trust explicitly:** Supply a `PinnedCertificateTrustPolicy` or custom `IXmlSignerTrustPolicy` enforcing validity windows, key usage (`DigitalSignature`), and minimum key sizes. Never trust unvalidated embedded `<ds:X509Certificate>` elements.
3. **Bound resources explicitly:** Configure `XmlSecurityLimits` (`MaxInputBytes`, `MaxDepth`, `MaxAttributesPerElement`, `MaxReferences`, `MaxDecodedBase64Bytes`, `MaxExpandedCanonicalBytes`, `MaxAggregateWorkUnits`) and `XmlSecurityAdmissionGate` for concurrent endpoints.
4. **Dispose results promptly:** `VerifiedXmlSelection`, `VerifiedBinarySelection`, `VerifiedXmlSignatureBundle`, and `DecryptedXmlResult` zero their pooled backing buffers with `CryptographicOperations.ZeroMemory` on `Dispose()`.

---

## Servicing, Dependency Auditing & Upgrade Checklist

1. **Keep .NET runtime servicing current:** `System.Text.Xml.Cryptography` delegates raw cryptographic primitives (`RSA`, `ECDsa`, `AesGcm`, `IncrementalHash`, `X509Certificate2`) to the host .NET runtime / OpenSSL / CNG provider. For framework-dependent apps, update the host shared framework (e.g., `.NET 10.0.16+` / `.NET 11.0.1+`); for self-contained / NativeAOT apps, rebuild with the latest serviced SDK/runtime pack.
2. **Audit packages on every release candidate:**
   ```bash
   dotnet list package --vulnerable --include-transitive
   ```
   Confirm `Microsoft.IdentityModel.Tokens.Saml`, `CoreWCF.*`, and `Microsoft.Bcl.Cryptography` carry no open advisories when deploying `System.Text.Xml.CoreWCF.Security`.
3. **Review release qualification evidence:** Full interoperability results, dependency audit, NativeAOT verification, and `#681` before/after measurements are recorded in [docs/evidence/p16/qualification-691.md](evidence/p16/qualification-691.md).
