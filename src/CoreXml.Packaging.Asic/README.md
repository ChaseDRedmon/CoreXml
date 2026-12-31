# CoreXml.Packaging.Asic

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Offline-first, NativeAOT-compatible ETSI EN 319 162-1 V1.1.1 ASiC-S and ASiC-E signed container writer and verifier for `net10.0` and `net11.0`, built on `CoreXml`, `CoreXml.Packaging.Zip`, `CoreXml.Cryptography`, and `CoreXml.Cryptography.XAdES`.

## Capabilities

- **Container profiles:** `ASiC-S` (`application/vnd.etsi.asic-s+zip`, single root-level data object) and `ASiC-E` (`application/vnd.etsi.asic-e+zip`, one or more payload entries with ODF 1.2 `META-INF/manifest.xml`).
- **XAdES Baseline levels:** Full `B-B`, `B-T`, `B-LT`, and `B-LTA` signing and verification using RSA, RSASSA-PSS, and ECDSA (P-256/P-384/P-521).
- **Zero legacy dependencies:** Built strictly over `XmlZipPackageWriter` and `XmlZipPackageReader` with zero direct `System.IO.Compression.ZipArchive`, `System.Xml.XmlReader`, `System.Xml.XmlWriter`, `System.Xml.XmlDocument`, `SignedXml`, or `System.Net.Http` dependencies.
- **Security hardening:**
  - Enforces raw stored-first `mimetype` entry at index 0, offset 0, compression method 0, zero extra field bytes, and no data descriptor.
  - Rejects duplicate and case-colliding entries, ZIP-slip paths, symlinks, nested archives, and streaming compression ratio bombs via `CoreXml.Packaging.Zip`.
  - Rejects DTDs, comments, processing instructions, duplicate IDs, unexpected attributes/elements, XSW payloads, and zero-signature wrappers in `META-INF/manifest.xml` and `META-INF/signatures*.xml`.
  - Enforces exact 1-to-1 bijection between `META-INF/manifest.xml` file entries and non-`META-INF/` ZIP entries for `ASiC-E`, and full signature coverage over all payload entries plus `META-INF/manifest.xml`.
  - Requires verified revocation issuer signatures by default (`RequireRevocationSignatures = true`) with zero ambient network calls.

## Standards References

- [ETSI EN 319 162-1](https://www.etsi.org/standards) (Associated Signature Containers)
- [ETSI EN 319 132-1](https://www.etsi.org/standards) (XAdES digital signatures)
- [OASIS OpenDocument v1.2 Part 3](https://docs.oasis-open.org/office/v1.2/os/OpenDocument-v1.2-os-part3.html) (Manifest schema)
