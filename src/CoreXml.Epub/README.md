# CoreXml.Epub

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible, bounded EPUB 3.3 OCF container reader, validator, Accessibility 1.1 / EU EAA reporter, and strictly non-cryptographic font de-obfuscation helper built on `CoreXml` and its S1–S3 companions.

## Features

- **Hardened OCF 3.3 Container Opening (`EpubPackage.Open`)**: Enforces stored-first `mimetype` (`application/epub+zip`), ZIP-slip, duplicate/case-colliding entry, symlink, and runtime decompression-bomb defenses through `CoreXml.Packaging.Zip.XmlZipPackageReader`, plus DTD-prohibited `META-INF/container.xml` and OPF 3.x parsing.
- **EPUB 3.3 Structural & Security Validation (`EpubValidator`)**:
  - OPF 3.x manifest/spine validation (duplicate `<metadata>`/`<manifest>`/`<spine>` checks, duplicate ID and resolved `href` detection, case-collision checks, missing entry checks, cycle-free fallback chain verification with bounded depth).
  - XHTML5 Navigation Document (`properties="nav"`) TOC checks and relative link verification.
  - SMIL 3.0 Media Overlays validation blocking external SSRF targets via `CoreXml.Linking.AllowlistedLinkResolverPolicy` (deny-all by default).
  - `META-INF/signatures.xml` verification via `CoreXml.Cryptography.XmlStreamingSignature.VerifyDetachedAsync`, enforcing pinned trust policy and modern algorithms (RSA-SHA256/384/512, RSA-PSS-SHA256, ECDSA-SHA256/384/512, SHA-256/384/512, Exclusive C14N 1.0 / Inclusive C14N 1.1).
  - Fail-closed rejection of legacy DRM algorithms (`AES-CBC`, `SHA-1` XMLDSig/digest, `RSA-PKCS1-v1.5`, `3DES`, `MD5`) in both `META-INF/signatures.xml` and `META-INF/encryption.xml` without weakening `CoreXml.Cryptography`.
  - Strict refusal to decrypt or permit encryption descriptors targeting `mimetype`, `META-INF/container.xml`, or `META-INF/encryption.xml`.
  - Embedded and standalone SVG sanitization through `CoreXml.Svg.Sanitizer.SvgSanitizer`.
- **Accessibility 1.1 / EU EAA Reporting (`EpubAccessibilityReport`)**: Extracts and evaluates `dc:language`, `dc:title`, Navigation Document presence/title, `schema:accessMode`, `schema:accessibilityFeature`, `schema:accessibilityHazard`, `schema:accessibilitySummary`, `schema:accessModeSufficient`, `dcterms:conformsTo`, `a11y:certifiedBy`, and `a11y:certifierCredential`.
- **Strictly Non-Cryptographic Font De-obfuscation (`EpubFontDeobfuscator`)**: Opt-in isolated helpers for EPUB 3.3 OCF IDPF SHA-1 first-1040-byte XOR (`http://www.idpf.org/2008/embedding`) and Adobe 16-byte first-1024-byte XOR (`http://ns.adobe.com/pdf/enc#RC`). These routines perform reversible obfuscation masking only and are **not** cryptographic encryption or DRM.

## Security Boundary Notes

- XHTML5, MathML, and SVG content documents inside EPUB archives remain untrusted markup. Downstream renderers **must** apply appropriate HTML/SVG sanitization and a restrictive Content Security Policy (CSP).
- This package depends only on `CoreXml.*` companion projects with zero external runtime NuGet packages.
- Validation covers core synthetic EPUB 3.3 structural and security invariants and does not claim W3C EPUBCheck certification.
