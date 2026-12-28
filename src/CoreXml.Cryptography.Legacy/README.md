# CoreXml.Cryptography.Legacy

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Quarantined, **explicitly opt-in** legacy XMLDSig and XML Encryption compatibility providers for `CoreXml.Cryptography` (for example, Carequality and TEFCA WCF `Basic256` / `Basic256Sha256` healthcare interoperability) plus pre-mirrored Stage-2 classical providers (`RSA-2048`, `P-256`, `AES-128-GCM`).

## Security Threat Model & Boundaries

Installing this package has **zero global side effects**: there is no ambient registry and no mutation of `CryptoConfig` or default `CoreXml.Cryptography` profiles. Every provider must be attached explicitly per profile.

Weak/retired algorithms carry real cryptographic risk and are permanently excluded from `CoreXml.Cryptography` core:

- **`RSA-SHA1` / `SHA-1` (`#rsa-sha1`, `#sha1`):** Vulnerable to chosen-prefix SHA-1 collision attacks. Prefer SHA-256/384/512 and RSASSA-PSS / ECDSA P-384+ / ML-DSA wherever peers permit.
- **`AES-256-CBC` / `AES-128-CBC` (ISO 10126 padding):** **Unauthenticated encryption (no MAC).** Vulnerable to ciphertext malleability and padding-oracle attacks if decryption errors or timing leak. This package uses constant-time padding validation, uniform `CXML_SEC_DECRYPTION_FAILED` errors, and `CryptographicOperations.ZeroMemory` — pair with an outer XMLDSig / WS-Security signature whenever peers support it.
- **`RSA PKCS#1 v1.5` (`#rsa-1_5`) and `RSA-OAEP-MGF1P`:** Vulnerable to Bleichenbacher / Manger adaptive chosen-ciphertext padding-oracle attacks on exposed decryption endpoints. All failures return uniform `CXML_SEC_DECRYPTION_FAILED`.

All providers preserve 100% of core XML defenses: DTD prohibition, `VerifiedXmlSelection` XSW binding, strict transform allowlists, bounded quotas, pinned trust policies, and zero-on-dispose buffer hygiene. All algorithms build exclusively on .NET 10 / .NET 11 BCL `System.Security.Cryptography` with **zero** `System.Security.Cryptography.Xml` dependency.

## Auditability (`CXML9004`, `CXML9006`)

Dependency lockfiles and SBOMs surface `CoreXml.Cryptography.Legacy` explicitly, Roslyn analyzer `CXML9004` flags direct references at build time, and `CXML9006` warns whenever unauthenticated legacy AES-CBC APIs are referenced without an enclosing `XmlLegacyEncryptionPolicy.EnsureOuterSignatureIfUnauthenticated(...)` check. For Carequality responder replies protected solely by TLS 1.2, leave `WsSecuritySoapValidationOptions.ResponseProtection = null`. Isolate legacy usage inside a dedicated interoperability adapter and suppress only with documented justification:

```csharp
#pragma warning disable CXML9004 // Isolated Carequality gateway route; TLS 1.2 enforced on replies (ResponseProtection = null).
XmlSignatureProfile inboundProfile = XmlLegacyProfiles.CarequalitySamlInbound;
#pragma warning restore CXML9004
```

## Rolling Eviction Path (`1.0 -> 2.0 -> 3.0`)

- **`1.0`:** Weak legacy algorithms (`RSA-SHA1`, `SHA-1`, `AES-CBC`, `RSA-1.5`, `RSA-OAEP-MGF1P`) live exclusively here; Stage-2 classical algorithms (`RSA-2048`, `P-256`, `AES-128-GCM`) are pre-mirrored here for early migration testing.
- **`2.0`:** Stage-2 classical algorithms are evicted from core into this package; `RSA-3072` and `P-384+` become deprecated and mirrored here.
- **`3.0`:** Remaining classical asymmetric algorithms move here; core retains post-quantum asymmetric primitives (`ML-DSA`, `ML-KEM`, `SLH-DSA`) plus quantum-safe symmetric/hashes.

For full documentation, see [CoreXml Cryptography Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md).
