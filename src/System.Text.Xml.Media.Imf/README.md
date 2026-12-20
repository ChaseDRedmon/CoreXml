# System.Text.Xml.Media.Imf

AOT-compatible (`IsAotCompatible=true`) SMPTE IMF package reader (`VOLINDEX`, `ASSETMAP`, `PKL`, `CPL`, `OPL`), canonical root path and symlink confinement guard, `O(1)` heap streaming MXF fixity verifier (`IncrementalHash`), and `SmpteSt4302TrustPolicy` (`IXmlSignerTrustPolicy` adapter over `System.Text.Xml.Cryptography`) targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml` and `System.Text.Xml.Cryptography` only (zero `System.Xml` APIs and zero external runtime NuGet packages)

## Features

- `ImfPackageReader`: streaming `Utf8XmlReader` parser for `VOLINDEX`, `ASSETMAP`, `PKL`, `CPL`, and `OPL` documents.
- Canonical IMP root path confinement (`ResolveAssetPath`) blocking traversal (`..`), absolute paths, backslashes, URI schemes, prefix-confusion attacks, and symlinks/reparse points on both intermediate directories and leaf files.
- `ImfIntegrityVerifier`: `O(1)` heap streaming SHA-256 / SHA-384 / SHA-512 fixity hashing using `IncrementalHash` and pooled buffers. Any optional legacy SHA-1 non-cryptographic bit-rot check is strictly isolated behind an explicitly warned opt-in flag separate from signature trust.
- `SmpteSt4302TrustPolicy`: `IXmlSignerTrustPolicy` adapter verifying RSA-SHA256+ signed `PKL`/`CPL` documents via `VerifiedXmlSelection` and rejecting SHA-1 XMLDSig fail-closed without weakening `System.Text.Xml.Cryptography`.

## Standards Note

No copyrighted SMPTE specifications or XSDs are vendored in this repository. Exact SMPTE ST 2067/429 schema year suffixes and SMPTE ST 2067-2:2020 digest/C14N clauses remain unverified against licensed specifications.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
