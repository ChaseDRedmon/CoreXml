# Ed25519, X25519, ECDH-ES, and HKDF BCL Readiness Evaluation

## Scope

This decision record captures the verified `.NET 10.0.8` (`net10.0`) and `.NET 11.0.1` (`net11.0`) Base Class Library (BCL) availability for modern XML signature and key-agreement primitives required by `System.Text.Xml.Cryptography` (Issue #955 / S2.1), including eDelivery AS4 2.0 wire identifiers.

## Verified BCL Reference Pack Findings

Inspected ref packs:
- `/home/chase/.dotnet/packs/Microsoft.NETCore.App.Ref/10.0.8/ref/net10.0/System.Security.Cryptography.xml`
- `/home/chase/.dotnet/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/System.Security.Cryptography.xml`

| Primitive | .NET 10.0.8 (`net10.0`) | .NET 11.0.1 (`net11.0`) | Shipped Posture |
| --- | --- | --- | --- |
| `ECDsa` (NIST P-256/P-384/P-521, IEEE P1363) | Present (`DSASignatureFormat.IeeeP1363FixedFieldConcatenation`) | Present | Enabled natively via BCL |
| `RSASignaturePadding.Pss` (SHA-256/384/512) | Present | Present | Enabled natively via BCL |
| `HMACSHA256` / `HMACSHA384` / `HMACSHA512` | Present | Present | Enabled natively via `XmlHmacLauAuthenticator` |
| `ECDiffieHellman` (NIST P-256/P-384/P-521 `DeriveRawSecretAgreement`) | Present | Present | Enabled natively via BCL |
| `HKDF` (RFC 5869 SHA-256) | Present | Present | Enabled natively via BCL |
| RFC 3394 AES Key Wrap (`kw-aes128` / `kw-aes256`) | Built over BCL `Aes.EncryptEcb`/`DecryptEcb` | Built over BCL `Aes.EncryptEcb`/`DecryptEcb` | Enabled internally via `AesKeyWrap` |
| Standalone `Ed25519` | **Absent** (only referenced inside `CompositeMLDsa`) | **Absent** (only referenced inside `CompositeMLDsa`) | Fail-closed (`UnsupportedProvider`) + opt-in `IXmlCustomSignatureProvider` |
| Standalone `X25519` | **Absent** | **Absent** | Fail-closed (`UnsupportedProvider`) + opt-in `IXmlKeyAgreementProvider` |

## Canonical W3C & eDelivery AS4 2.0 Algorithm URIs

| Purpose | Constant (`XmlSecurityAlgorithmUris`) | URI |
| --- | --- | --- |
| EdDSA Ed25519 signature | `Ed25519` | `http://www.w3.org/2021/04/xmldsig-more#eddsa-ed25519` |
| X25519 key agreement | `X25519` | `http://www.w3.org/2021/04/xmldsig-more#x25519` |
| HKDF key derivation | `Hkdf` | `http://www.w3.org/2021/04/xmldsig-more#hkdf` |
| AES-128 Key Wrap (RFC 3394) | `Aes128KeyWrap` | `http://www.w3.org/2001/04/xmlenc#kw-aes128` |
| AES-256 Key Wrap (RFC 3394) | `Aes256KeyWrap` | `http://www.w3.org/2001/04/xmlenc#kw-aes256` |
| AES-128-GCM content encryption | `Aes128Gcm` | `http://www.w3.org/2009/xmlenc11#aes128-gcm` |
| ECDH-ES key agreement | `EcdhEs` | `http://www.w3.org/2009/xmlenc11#ECDH-ES` |
| RSASSA-PSS (SHA-256/384/512) | `RsaPssSha256` / `384` / `512` | `http://www.w3.org/2007/05/xmldsig-more#sha{256,384,512}-rsa-MGF1` |
| HMAC (SHA-256/384/512) | `HmacSha256` / `384` / `512` | `http://www.w3.org/2001/04/xmldsig-more#hmac-sha{256,384,512}` |
| Inclusive C14N 1.0 with comments | `InclusiveC14n10WithComments` | `http://www.w3.org/TR/2001/REC-xml-c14n-20010315#WithComments` |

## Zero-External-Dependency Decision

`System.Text.Xml.Cryptography` maintains a **zero external cryptographic dependency** policy (no BouncyCastle, libsodium, OpenSSL P/Invoke, or `NSec` references):

1. All natively supported modern algorithms (`ECDSA` P-256/P-384/P-521, `RSASSA-PSS`, `HMAC-SHA256/384/512`, `ECDH-ES` over NIST curves, `HKDF-SHA256`, RFC 3394 `AES-KW`, and `AES-128/256-GCM`) are implemented directly on the .NET BCL with `IsAotCompatible=true` on both `net10.0` and `net11.0`.
2. `XmlCryptoProviderCapabilities.IsSupported(XmlSignatureAlgorithm.Ed25519)` and `IsSupported(XmlKeyManagementAlgorithm.X25519HkdfSha256Aes128KeyWrap)` return `false` by default and `EnsureSupported(...)` throws `XmlSecurityException` with `XmlSecurityFailureKind.UnsupportedProvider` (`STX_SEC_UNSUPPORTED_PROVIDER_SIGNATURE` / `STX_SEC_UNSUPPORTED_PROVIDER_KEYMGMT`).
3. Protocol integrations and future .NET releases that provide standalone `Ed25519` / `X25519` can plug in cleanly without changing core wire handling via:
   - `IXmlCustomSignatureProvider` (on `XmlSigningCredentials`, `XmlSigningOptions`, and `XmlVerificationOptions`), enforcing exact 64-byte Ed25519 signature wire length.
   - `IXmlKeyAgreementProvider` (on `XmlEncryptionOptions` and `XmlDecryptionOptions`), feeding derived shared secrets into the library's existing `HKDF-SHA256` -> `AesKeyWrap` -> `AesGcm` pipeline.
4. Permanent security bans remain unchanged and fail closed: SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5 key transport, legacy XPath 1.0/XSLT transforms, `ds:RetrievalMethod`, external URI/network fetches, and DTDs.

## Follow-Up Trigger

Revisit native `Ed25519` / `X25519` capability flags when a future .NET runtime ships standalone `Ed25519` and `X25519` types in `System.Security.Cryptography`.
