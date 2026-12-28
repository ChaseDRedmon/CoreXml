# CoreXml.Fpml

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Streaming, NativeAOT-compatible (`IsAotCompatible=true`) FpML 5.13/5.14 companion library for `CoreXml` targeting `net10.0` and `net11.0`.

> **Conformance note:** This package validates synthetic FpML 5.13/5.14 envelopes, internal `id`/`href` graphs, and representative XPath 2.0 rules with zero network I/O. Official FpML 5.14 publication dates and external ISDA rule suites remain to be verified separately.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Catalogs`, `CoreXml.Linking`, `CoreXml.Schema`, and `CoreXml.XPath2` (zero `System.Xml` DOM/reader/writer or third-party runtime dependencies)

## Features

- **Streaming Envelope Reader (`FpmlEnvelopeReader`):** Parses FpML 5.13/5.14 envelopes (`dataDocument`, `requestConfirmation`, `executionNotification`, `nonpublicExecutionReport`, etc.) with exact `decimal` preservation (zero binary `float`/`double` rounding), duplicate `id` and header rejection, unknown-element skipping, and DTD/XXE refusal.
- **Bounded `id`/`href` Resolver (`FpmlReferenceGraph`):** Reuses `CoreXml.Linking.XmlFragmentResolver` to enforce unique IDs, reject external/SSRF `href` URIs, detect reference cycles, and bound traversal depth and diamond-DAG expansion.
- **XPath 2.0 Rule Packs (`FpmlRulePack`):** Representative FpML 5.13 and 5.14 validation packs executed via `CoreXml.XPath2` over a single parsed `XmlDocument`.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
- [FpML Specifications](https://www.fpml.org/)
