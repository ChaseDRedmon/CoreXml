# CoreXml.Saml2

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Standalone, bounded, NativeAOT-compatible OASIS SAML 2.0 (2005-03-15) WebSSO protocol serialization, metadata reading/writing/verification, HTTP-Redirect (DEFLATE + detached signature) and HTTP-POST bindings, and `EncryptedAssertion` decrypt-then-verify processing built exclusively on `CoreXml` and `CoreXml.Cryptography`.

## Dependency Boundary

- Depends **only** on `CoreXml` and `CoreXml.Cryptography` on `net10.0` and `net11.0`.
- **Zero** `Microsoft.IdentityModel.*` runtime dependencies.
- **Zero** `System.Xml.XmlReader`, `System.Xml.XmlWriter`, `System.Xml.XmlDocument`, or `System.Security.Cryptography.Xml.SignedXml` usage.
- Full NativeAOT compatibility (`IsAotCompatible=true`).

## Features

- **Metadata (`Saml2MetadataReader`, `Saml2MetadataWriter`, `Saml2MetadataVerifier`)**: `md:EntityDescriptor`, `md:EntitiesDescriptor`, `IDPSSODescriptor`, `SPSSODescriptor`, signing and encryption `md:KeyDescriptor` (with multi-key rollover into `Saml2TrustedEntity` and `PinnedCertificateTrustPolicy`), `SingleSignOnService`, `SingleLogoutService`, `AssertionConsumerService`, and `validUntil` / `cacheDuration` validation.
- **Protocol (`Saml2ProtocolSerializer`, `Saml2ProtocolVerifier`)**: `AuthnRequest`, `Response`, `LogoutRequest`, `LogoutResponse`, `Assertion`, `Subject`, `NameID`, `Conditions` (`NotBefore`, `NotOnOrAfter`, `AudienceRestriction`), `AuthnStatement`, `AttributeStatement`, and `Status`, preserving exact whitespace on signed tokens and enforcing `XmlIdAttributeRule.SamlId` (`ID`).
- **HTTP-Redirect Binding (`Saml2HttpRedirectBinding`)**: Bounded raw RFC 1951 `DEFLATE` compression and decompression enforcing both `MaxDecompressedBytes` and `MaxCompressionRatio` incrementally during inflation to defeat DEFLATE bombs before allocating full output. Detached query-string signing and verification over exact raw percent-encoded bytes using RSA-SHA256/384/512, RSASSA-PSS-SHA256/384/512, and ECDSA-SHA256/384/512 (IEEE P1363 fixed-field concatenation matching `CoreXml.Cryptography`). Enforces exact parameter ordering and rejects duplicate parameters, unexpected parameters, and weak algorithms (`rsa-sha1`, `dsa-sha1`, MD5).
- **HTTP-POST Binding (`Saml2HttpPostBinding`)**: Bounded Base64 encode/decode with HTML-free form payload handling and XMLDSig verification via `Saml2ProtocolVerifier`.
- **EncryptedAssertion (`Saml2EncryptedAssertionProcessor`)**: Decrypt-then-verify via `XmlEncryption` (`AES-128/256-GCM` with `RSA-OAEP-SHA256` or `ECDH-ES+HKDF+AES-KW`) and `VerifiedXmlSelection`, preserving exact signed bytes and rejecting unauthenticated AES-CBC ciphertexts and tampered payloads fail-closed.

## Security Defaults

- **Comment and PI injection defense**: SAML identifier and value elements (`NameID`, `Issuer`, `Audience`, `NameIDFormat`, `AuthnContextClassRef`, `StatusMessage`, `AttributeValue`, etc.) are scanned with `SkipComments = false` and `SkipProcessingInstructions = false` on raw wire and decrypted bytes before verification; any comment or processing instruction inside these elements fails closed.
- **XML Signature Wrapping (XSW 1–8) defense**: Enforces unique `ID` attributes across the entire document, validates exact parent-child structural slots (e.g., `samlp:Response/saml:Assertion`), enforces a single `ds:Signature` on the expected element, and consumes strictly `VerifiedXmlSelection.OpenVerifiedDocument()` / authenticated slice bytes.
- **Algorithm allowlist**: SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5 key transport, legacy XPath 1.0/XSLT transforms, `ds:RetrievalMethod`, external URI/network fetches, and DTDs are permanently rejected fail-closed.
- **0.2.0 hardening**: Adds `Saml2Limits.MaxCertificatesPerEntity` and `Saml2Limits.MaxCandidateVerificationAttempts`, delegates strict timestamp parsing to `XmlScalar.TryParseXsdDateTime`, hardens multi-BOM handling, and ships strong-name signed (`PublicKeyToken=cb1b1974a756f606`).

## Wire Format Notes

- HTTP-Redirect `ECDSA-SHA256/384/512` detached signatures use IEEE P1363 fixed-field concatenation (`r || s`: 64 bytes for P-256, 96 bytes for P-384, 132 bytes for P-521), matching `CoreXml.Cryptography` and RFC 6931 XMLDSig ECDSA formatting.
- Reference specifications: https://docs.oasis-open.org/security/saml/v2.0/
