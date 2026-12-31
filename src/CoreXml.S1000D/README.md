# CoreXml.S1000D

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Air-gapped, NativeAOT-compatible (`IsAotCompatible=true`) S1000D (Issues 4.1-6.0) companion library built directly on `CoreXml` and its S1-S3 companion packages, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Packaging.Zip`, `CoreXml.Catalogs`, `CoreXml.Linking`, `CoreXml.XPath`, `CoreXml.XPath2`, `CoreXml.Schematron`, `CoreXml.Svg.Sanitizer`, and `CoreXml.DtdInfoset` (zero `System.Xml` DOM/Reader/XPath/XSLT or third-party runtime dependencies).

## Capabilities

- **DMC / PMC / ICN Identifiers:** `DmcParser`, `PmcParser`, and `IcnParser` covering S1000D Issues 4.1 through 6.0, including 3-digit and 5-digit issue numbers (Issue 5.0/6.0).
- **Layered BREX Validation:** `BrexValidator` resolves `<brexDmRef>` chains with cycle and depth caps, evaluates rules using XPath 1.0 or XPath 2.0 (plus optional ISO Schematron companion checks), fails closed on missing or external references, and disallows XSLT.
- **Applicability Evaluation:** `ApplicabilityEvaluator` evaluates PCT / ACT / CCT cross-reference tables and boolean `<applic>` trees (`and`, `or`, `not`, ranges, multi-value pipe lists) with bounded depth and node quotas.
- **Air-Gapped CSDB Package Reader:** `CsdbPackageReader` reads bounded ZIP CSDBs (`XmlZipPackageReader`) and lexically/symlink-jailed directory CSDBs with OASIS XML Catalog support (`Catalogs`), SSRF-blocked `xlink:href` ICN resolution (`Linking`), SVG ICN sanitization (`Svg.Sanitizer`), and opt-in catalog-jailed DTD unparsed entity (`NDATA`) ICN extraction (`DtdInfoset`).
- **ITAR Privacy-Safe Diagnostics:** Enabled by default. Exceptions and diagnostics never emit raw XML snippets, local filesystem paths, temp spill paths, external URLs, or unsanitized inner exception details.

## Open External Verifications & Scope Exclusions

- **Open external verifications:** Exact S1000D Issue 6.0 schema filenames, ATA iSpec 2200 chapter-level XSD/DTD splits, and the final effective publication date of `MIL-STD-40051E` remain unverified external checks; no paid ISO PDFs, commercial A4A/ATA iSpec 2200 DTDs, or ITAR/restricted MIL-STD manuals are bundled.
- **Out of scope:** XSLT/FOSI rendering and legacy SHA-1 downgrade compatibility are intentionally excluded.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
