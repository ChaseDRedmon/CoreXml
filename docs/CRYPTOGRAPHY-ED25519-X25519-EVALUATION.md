# Ed25519, X25519, ECDH-ES, and HKDF BCL Readiness Evaluation

## Scope

This decision record captures the verified `.NET 10.0.16` (`net10.0`) and `.NET 11.0.1` (`net11.0`) Base Class Library (BCL) availability for modern XML signature and key-agreement primitives required by `System.Text.Xml.Cryptography` (Issue #955 / S2.1, refreshed under Issue #1011 / S2b.7), including eDelivery AS4 2.0 wire identifiers. Earlier measurements against `.NET 10.0.8` remain superseded by the `10.0.16` servicing baseline.

## Verified BCL Reference Pack Findings

Inspected ref packs:
- `/home/chase/.dotnet/packs/Microsoft.NETCore.App.Ref/10.0.16/ref/net10.0/System.Security.Cryptography.xml`
- `/home/chase/.dotnet/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/System.Security.Cryptography.xml`

Neither installed ref pack (`10.0.16` nor `11.0.1`) ships standalone `Ed25519` or `X25519` / `X25519DiffieHellman` types. In both ref packs, `Ed25519` appears only as `CompositeMLDsaAlgorithm.MLDsa44WithEd25519` and `CompositeMLDsaAlgorithm.MLDsa65WithEd25519` (6 line hits, 2 member declarations; `X25519` has 0 hits). Upstream tracking issues: `Ed25519` in [`dotnet/runtime#63174`](https://github.com/dotnet/runtime/issues/63174) (open: `[API Proposal]: Add support for Ed25519`) and `X25519` in [`dotnet/runtime#126206`](https://github.com/dotnet/runtime/issues/126206) (closed: `[API Proposal]: X25519DiffieHellman`, still absent in the installed `10.0.16` and `11.0.1` ref packs).

| Primitive | .NET 10.0.16 (`net10.0`) | .NET 11.0.1 (`net11.0`) | Shipped Posture |
| --- | --- | --- | --- |
| `ECDsa` (NIST P-256/P-384/P-521, IEEE P1363) | Present (`DSASignatureFormat.IeeeP1363FixedFieldConcatenation`) | Present | Enabled natively via BCL |
| `RSASignaturePadding.Pss` (SHA-256/384/512) | Present | Present | Enabled natively via BCL |
| `HMACSHA256` / `HMACSHA384` / `HMACSHA512` | Present | Present | Enabled natively via `XmlHmacLauAuthenticator` |
| `ECDiffieHellman` (NIST P-256/P-384/P-521 `DeriveRawSecretAgreement`) | Present | Present | Enabled natively via BCL |
| `HKDF` (RFC 5869 SHA-256) | Present | Present | Enabled natively via BCL |
| RFC 3394 AES Key Wrap (`kw-aes128` / `kw-aes256`) | Built over BCL `SymmetricAlgorithm.EncryptEcb`/`DecryptEcb` | Built over BCL `SymmetricAlgorithm.EncryptEcb`/`DecryptEcb` | Enabled internally via `AesKeyWrap` |
| Standalone `Ed25519` | **Absent** (`CompositeMLDsaAlgorithm.MLDsa44WithEd25519` and `MLDsa65WithEd25519` only) | **Absent** (`CompositeMLDsaAlgorithm.MLDsa44WithEd25519` and `MLDsa65WithEd25519` only) | Fail-closed (`UnsupportedProvider`) + opt-in `IXmlCustomSignatureProvider` |
| Standalone `X25519` / `X25519DiffieHellman` | **Absent** (0 matches) | **Absent** (0 matches) | Fail-closed (`UnsupportedProvider`) + opt-in `IXmlKeyAgreementProvider` |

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

## Optional Companion Package Evaluation Criteria

Because the core `System.Text.Xml.Cryptography` package keeps a zero-external-dependency, fail-closed posture (`IXmlCustomSignatureProvider` and `IXmlKeyAgreementProvider`), any turnkey Curve25519 integration before BCL support lands belongs in an optional separate companion package (for example, `System.Text.Xml.Cryptography.Curve25519`). No companion package is currently committed; any proposal should be evaluated against the matrix below:

| Candidate Backend | NativeAOT & Trimming | Native Binary / Packaging | Cross-Platform Coverage | Security & Maintenance Posture |
| --- | --- | --- | --- | --- |
| `NSec.Cryptography` (libsodium) | Compatible with explicit P/Invoke wrapper checks; verify zero reflection warnings on `net10.0` and `net11.0` | Ships native `libsodium` assets per RID (increases package size and RID matrix complexity) | Good across Windows/Linux/macOS desktop/server RIDs; verify musl/arm64 targets | Constant-time audited libsodium implementation; requires tracking both `NSec` and bundled `libsodium` advisories |
| `BouncyCastle.Cryptography` | Pure managed IL; verify `ILLink`/ILC trim safety and allocations on target TFMs | Managed-only (no native RID assets), larger IL footprint | Universal across all .NET RIDs | Pure C# Curve25519 avoids native loader issues, but carries a broad transitive surface and requires careful constant-time/update review |
| Direct OpenSSL P/Invoke (`libcrypto`) | Compatible via `LibraryImport`; zero extra managed dependencies | No bundled native binary (relies on host OpenSSL 3.x ABI) | Linux/macOS (Homebrew/custom paths); poor out-of-the-box story on Windows | Delegates primitives to OS FIPS/patched OpenSSL, but introduces ABI-versioning, dynamic-loader, and error-handling risk |

Required gates before shipping any optional Curve25519 companion package:
1. Core `System.Text.Xml.Cryptography` retains zero external cryptographic dependencies and continues to fail closed when no provider is registered.
2. Provider implements `IXmlCustomSignatureProvider` (strictly enforcing 64-byte Ed25519 signatures) and `IXmlKeyAgreementProvider` (feeding raw 32-byte X25519 shared secrets into the existing `HKDF-SHA256` -> `AesKeyWrap` -> `AesGcm` pipeline).
3. Passes `IsAotCompatible=true`, `PublishAot=true`, and `PublishTrimmed=true` smoke execution with `TreatWarningsAsErrors=true` on both `net10.0` and `net11.0`.
4. Covers RFC 8032 (Ed25519), RFC 7748 (X25519), and eDelivery AS4 2.0 test vectors, including low-order point / all-zero shared secret rejection and strict `NuGetAudit` cleanliness.
5. Clear license, supply-chain, and security-advisory ownership documented in `THIRD-PARTY-NOTICES.md`.

## Follow-Up Trigger

Revisit native `Ed25519` / `X25519` capability flags when a future .NET runtime ships standalone `Ed25519` and `X25519` types in `System.Security.Cryptography` (see [`dotnet/runtime#63174`](https://github.com/dotnet/runtime/issues/63174) for `Ed25519` and [`dotnet/runtime#126206`](https://github.com/dotnet/runtime/issues/126206) for `X25519DiffieHellman`).
