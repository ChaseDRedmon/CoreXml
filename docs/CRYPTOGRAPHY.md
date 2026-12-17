# XML Cryptography & Message Security Guide

`System.Text.Xml` ships XML security in two optional companion packages so core XML serialization stays dependency-free and SOAP/CoreWCF security stays strictly opt-in:

| Package | Runtime Dependencies | NativeAOT / Trim Status | Use For |
| --- | --- | --- | --- |
| **`System.Text.Xml.Cryptography`** | `System.Text.Xml` and `System.Text.Xml.XPath` (**zero** `System.Security.Cryptography.Xml`, CoreWCF, or IdentityModel dependencies) | Verified `PublishAot=true` (`0` trim/ILC warnings) with source-generated `XmlSerializerContext` on tested contracts (`net10.0`, `net11.0`). No general AOT claim for reflection-based `XmlSerializer` overloads. | Streaming UTF-8 Exc-C14N 1.0 / Inclusive C14N 1.0 & C14N 1.1 (`Utf8Canonicalizer`), bounded preflight (`XmlSecurityPreflight`), enveloped/enveloping/detached/multi-reference XMLDSig (`XmlEnvelopedSignature`, `XmlStreamingSignature`), W3C XPath Filter 2.0 (`XmlDsigXPathFilter2Transform`), `ds:KeyInfo` matching (`XmlKeyInfoMatcher`), and XML Encryption 1.1 AES-GCM + RSA-OAEP-SHA256 including detached binary AEAD/`CipherReference` (`XmlEncryption`). |
| **`System.Text.Xml.CoreWCF.Security`** | `System.Text.Xml`, `System.Text.Xml.Cryptography`, `System.Text.Xml.CoreWCF`, `Microsoft.IdentityModel.Tokens.Saml`, `Microsoft.Bcl.Cryptography` | **Not NativeAOT-compatible** (CoreWCF & IdentityModel rely on dynamic/reflection dispatch). Supported on framework-dependent and self-contained CoreCLR (`net10.0`, `net11.0`). | Pre-dispatch ASP.NET Core middleware for IHE XUA SAML 2.0 including Bearer, Holder-of-Key, and Sender-Vouches (`XuaSoapSecurityMiddleware`), WS-Security 1.1.1 SOAP 1.2 signatures & encryption (`WsSecuritySoapMiddleware`), WS-Trust 1.3/1.4 RST/RSTR/RSTRC (`WsTrustSerializer`), and SwA 1.1.1 / MTOM-XOP attachment security (`SoapAttachmentMiddleware`). |

---

## Supported Security Profiles & Explicit Non-Goals

- **Canonicalization:** Exclusive XML C14N 1.0 (with and without comments, plus `InclusiveNamespaces PrefixList`), Inclusive C14N 1.0 (without comments), and **Canonical XML 1.1** (`XmlCanonicalizationAlgorithm.InclusiveC14n11WithoutComments` and `XmlCanonicalizationAlgorithm.InclusiveC14n11WithComments`, also exposed on `XmlTransformAlgorithm`).
- **XMLDSig 1.1:** RSA-SHA256/384/512 (`>= 2048`-bit minimum key size); SHA-256/384/512 digests; enveloped, enveloping (`<ds:Object>` XML & Base64), detached (binary, Base64, canonicalized XML), and bounded multi-reference layouts; **W3C XPath Filter 2.0** (`XmlDsigXPathFilter2Transform`, `XmlTransformAlgorithm.XPathFilter2` with `Intersect`/`Subtract`/`Union` clauses backed by `System.Text.Xml.XPath`); and bounded constant-time `ds:KeyInfo` parsing/matching via `XmlKeyInfoMatcher` (`ds:X509Certificate`, `ds:X509SKI`, `ds:RSAKeyValue`, `dsig11:ECKeyValue`; rejects `ds:RetrievalMethod` and conflicting key bindings fail-closed). ECDSA-SHA256/384/512 is currently recognized in algorithm/trust-policy metadata and `XmlKeyInfoMatcher` (not enabled for `XmlEnvelopedSignature` / `XmlStreamingSignature` signing or verification). Legacy SHA-1, MD5, legacy XMLDSig XPath 1.0 transform (`REC-xpath-19991116`), XSLT, external `http://`/`file://` URIs, DTDs, and entity expansion are **permanently rejected**.
- **XML Encryption 1.1:** Authenticated `AES-256-GCM` / `AES-128-GCM` (`#Element` and `#Content` modes) with `RSA-OAEP` (`SHA-256` + `MGF1-SHA256`), plus **detached binary AEAD / `<xenc:CipherReference>`** via `XmlEncryptionProfile.DetachedAes256GcmRsaOaepSha256V1` and `XmlEncryption.EncryptDetachedBinary` / `DecryptDetachedBinary` (returning `<xenc:EncryptedData>` XML paired with raw `IV || CT || Tag` binary payloads). Legacy `AES-CBC` and `RSAES-PKCS1-v1_5` are **permanently rejected**. Encryption alone provides confidentiality and ciphertext integrity — pair with XMLDSig (`SignThenEncrypt`) when sender authenticity is required.
- **SOAP / Healthcare Middleware (`System.Text.Xml.CoreWCF.Security`):** Runs **before `UseServiceModel()`** so untrusted, replayed, oversized, or tampered SOAP 1.2 envelopes are rejected with a privacy-safe SOAP 1.2 Fault before CoreWCF dispatch.
  - **XUA SAML 2.0 confirmation profiles:** Supports Bearer, **Holder-of-Key**, and **Sender-Vouches** (`Saml2SubjectConfirmationMethods`, `HolderOfKeyProofSources`, `XuaProofOfPossession` binding SOAP message signature or mutual-TLS client certificate proof-of-possession against `SubjectConfirmationData/ds:KeyInfo`). **XUA alone does not protect `<s:Body>`:** `AuthenticatedXuaContext.SoapBodyIsProtected` is `false` unless combined with `WsSecuritySoapProfile` (`#688`).
  - **WS-Trust 1.3 / 1.4:** Bounded, DTD-prohibiting UTF-8 serializer/deserializer (`WsTrustSerializer`) for `RequestSecurityToken` (RST), `RequestSecurityTokenResponse` (RSTR), and `RequestSecurityTokenResponseCollection` (RSTRC), preserving exact `wst:RequestedSecurityToken` whitespace so issued SAML 2.0 XMLDSig signatures verify intact.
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
4. **Dispose results promptly:** `VerifiedXmlSelection`, `VerifiedBinarySelection`, `VerifiedXmlSignatureBundle`, `DecryptedXmlResult`, `DetachedEncryptedBinaryResult`, and `DetachedDecryptedBinaryResult` zero their pooled backing buffers with `CryptographicOperations.ZeroMemory` on `Dispose()`.

---

## Servicing, Dependency Auditing & Upgrade Checklist

1. **Keep .NET runtime servicing current:** `System.Text.Xml.Cryptography` delegates raw cryptographic primitives (`RSA`, `ECDsa`, `AesGcm`, `IncrementalHash`, `X509Certificate2`) to the host .NET runtime / OpenSSL / CNG provider. For framework-dependent apps, update the host shared framework (e.g., `.NET 10.0.16+` / `.NET 11.0.1+`); for self-contained / NativeAOT apps, rebuild with the latest serviced SDK/runtime pack.
2. **Audit packages on every release candidate:**
   ```bash
   dotnet list package --vulnerable --include-transitive
   ```
   Confirm `Microsoft.IdentityModel.Tokens.Saml`, `CoreWCF.*`, and `Microsoft.Bcl.Cryptography` carry no open advisories when deploying `System.Text.Xml.CoreWCF.Security`.
3. **Review release qualification & benchmark evidence:** Full interoperability results, dependency audit, NativeAOT verification, and before/after measurements are recorded in [docs/evidence/p16/qualification-691.md](evidence/p16/qualification-691.md), [docs/evidence/p16/canonicalization-684-305.md](evidence/p16/canonicalization-684-305.md), [docs/evidence/p17/tier1-benchmarks.md](evidence/p17/tier1-benchmarks.md), and [docs/evidence/p22/p22-simd-qualification.md](evidence/p22/p22-simd-qualification.md).

---

## Measured Performance & Allocation Highlights (`2fd45ae0`, Post-P22 SIMD)

Measured on Linux x64 (Ryzen 9 5900X AVX2, `.NET 10.0.8` and `.NET 11.0.1`) against platform `System.Security.Cryptography.Xml` (`XmlDocument` + `XmlDsigExcC14NTransform` + `SignedXml`) — full methodology distinguishing streaming `O(depth × width)` scratch, pooled working set / RSS, and per-op GC allocations is recorded in [docs/evidence/p22/p22-simd-qualification.md](evidence/p22/p22-simd-qualification.md):

| Workload / Operation | Baseline (Platform / P17) | `System.Text.Xml` (`2fd45ae0`) | Improvement |
| --- | ---: | ---: | ---: |
| **Streaming Exc-C14N + SHA-256** (`16.63 MiB`, `.NET 10` / `.NET 11`) | `424.9 ms` / `435.9 ms` · `674.17–674.16 MiB` (`4,333 Gen0/1k`) · `869–953 MiB` RSS | **`77.4 ms` / `79.0 ms` · `2.81 KiB` (`0 Gen0`) · `447–466 MiB` RSS** | **5.49×–5.52× faster · 245,285×–245,286× less GC alloc · ~2.0× lower RSS** |
| **Enveloped XMLDSig Verify** (`16.63 MiB`, `.NET 10` / `.NET 11`) | `905.9 ms` / `821.9 ms` · `906.90 MiB` (`6,000–6,667 Gen0/1k`) · `1,246–948 MiB` RSS | **`213.3 ms` / `214.8 ms` · `18.78 KiB` (`0 Gen0`) · `517–410 MiB` RSS** | **3.83×–4.25× faster · 49,446× less GC alloc · 2.31×–2.41× lower RSS** |
| **Bounded Security Preflight** (`16.63 MiB`, `.NET 10` / `.NET 11`) | `66.3 ms` / `68.1 ms` · `11.63–11.61 KiB` (P17) | **`55.2 ms` / `54.1 ms` · `4.52–4.54 KiB` (`0 Gen0`) · `306–310 MiB` RSS** | **-16.8% to -20.7% p50 · -60.9% to -61.1% GC alloc vs. P17** *(17,697× vs. P16)* |
| **Enveloping `<ds:Object>` Verify** (`4 KiB`, `.NET 11`) | `943.8 µs` · `370.6 KiB` (`SignedXml`) | **`199.8 µs` · `20.2 KiB` (`0 Gen0`)** | **4.72× faster · 18.3× less GC alloc** |
| **Detached Base64 Stream Verify** (`1 MiB` decoded / `1.37 MiB` wire, `.NET 11`) | N/A (not 1-pass streaming in `SignedXml`) | **`763.4 µs` (`1.28 GiB/s` decoded · `1.75 GiB/s` wire) · `17.1 KiB` (`0 Gen0`)** | **SIMD Base64 whitespace compaction + decode + SHA-256** |
| **Detached Binary Stream Verify** (`16 MiB`, `.NET 11`) | N/A (not 1-pass streaming in `SignedXml`) | **`7.63 ms` (`>2.0 GiB/s`) · `16.8 KiB` (`0 Gen0`)** | **1-pass streaming over `Stream` / `PipeReader`** |
| **XML Encryption 1.1 Decrypt** (`1 MiB`, `.NET 11`) | `StringBuilder` + `ArrayPool` doubling (pre-P22) | **`4.82 ms` · `1.05 MiB` (`0 Gen0`) · `203.2 MiB` RSS** | **Direct UTF-8 SIMD Base64 compaction + decode** |
| **WS-Security SOAP 1.2** (`SignedOnly` protect / validate, `.NET 11`, p50) | `763.4 µs` / `111.6 KiB` · `529.8 µs` / `148.6 KiB` (P17) | **`864.5 µs` / `87.4 KiB` · `578.0 µs` / `106.2 KiB` (`0 Gen0`)** | **-21.7% / -28.6% GC alloc vs. P17** |
