# System.Text.Xml.Cryptography

Optional, bounded XML security contracts, trust policy, resource limits, and verified-content ownership for `System.Text.Xml` on `.NET 10` and `.NET 11`.

## Dependency Boundary

- Core `System.Text.Xml` and `System.Text.Xml.SourceGeneration` have **no dependency** on `System.Text.Xml.Cryptography`, `System.Security.Cryptography.Xml`, `Microsoft.IdentityModel.*`, or `CoreWCF`.
- `System.Text.Xml.Cryptography` depends only on `System.Text.Xml` and the .NET shared framework cryptography libraries.
- SOAP, CoreWCF, SAML, and multipart attachment protocol integrations live in separate optional packages.

## Security Model (#682)

- **Immutable versioned profiles & allowlists:** Fixed URI maps for digest, signature, canonicalization, transform, content encryption, and key management algorithms; unknown URIs and unavailable providers fail closed.
- **Bounded preflight:** Enforces DTD prohibition, external-reference rejection, document-wide ID uniqueness, exact target location, and explicit resource quotas (`XmlSecurityLimits`) before large allocations or cryptographic operations.
- **Verified-content ownership:** `VerifiedXmlSelection` exposes only the authenticated target slice (`OpenVerifiedDocument()`, `Deserialize<T>(...)`, `TryCopyVerifiedUtf8(...)`), preventing mutation between validation and deserialization and hiding untrusted sibling XML.
- **Caller-owned trust & key custody:** `IXmlSignerTrustPolicy` and `PinnedCertificateTrustPolicy` treat message `<ds:KeyInfo>` as untrusted input, support key rotation, never export private keys, and never dispose caller-owned certificates.
- **Privacy-safe errors:** `XmlSecurityException` reports bounded, generic public messages and constant diagnostic `FailureCode` values without leaking keys, patient data, or cryptographic oracle details.

## Current Stage

This package currently provides the P16.2 (`#682`) contract, allowlists, trust policy, limits, admission gate, preflight analyzer, and verified-content container. Full XMLDSig sign/verify (`#683`), streaming UTF-8 canonicalization (`#684`), streaming/enveloping/detached layouts (`#685`), and authenticated XML Encryption 1.1 (`#686`) build on this contract in subsequent milestone stages.
