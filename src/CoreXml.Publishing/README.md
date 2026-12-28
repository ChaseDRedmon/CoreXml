# CoreXml.Publishing

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

NativeAOT-compatible, bounded XML publishing companion library built on `CoreXml` and its S1–S3 companions (`Catalogs`, `Linking`, `RelaxNg`, `DtdInfoset`, `XPath2`, and `Schematron`).

## Features

- **Streaming `OnixFeedReader` (ONIX 3.0 / 3.1 + Codelist 196 EAA)**: Chunked `Utf8XmlReader` over any `Stream` yielding `<Product>` records with bounded `O(1)` heap across `100k`+ records, DTD/XXE refusal, duplicate `<Header>` rejection, reference-tag and core short-tag parsing, and Codelist 196 accessibility summary checks.
- **DITA 1.3 / pre-release 2.0 `DitaMapResolver`**: Class-token dispatch (`@class`) backed by opt-in `DtdInfosetReader` and `CatalogJailedDtdResolver` (zero network fetches, bounded entity expansion), `keyscope` precedence with upward qualified propagation, `conref`/`conkeyref` resolution with strict cycle/depth/expansion caps, and `DitavalFilter` conditional filtering.
- **DocBook 5.1 / 5.2 `DocBookAssemblyProcessor`**: Offline XInclude expansion via `CatalogIncludeResolver`, assembly `<resources>`/`<structure>`/`<module>` resolution with duplicate-ID and cycle checks, and RELAX NG (`.rng`/`.rnc`) or NVDL validation via `CoreXml.RelaxNg` (with minimal clean-room synthetic schemas and full override support).
- **Scholarly Publishing Profile Helpers (`PublishingProfileValidator`)**: Offline clean-room Schematron (`queryBinding="xpath2"`) and catalog-backed validation helpers for **JATS 1.4**, **BITS 2.2**, **Crossref 5.5.0**, and **DataCite 4.6**, plus opt-in catalog-jailed MathML/JATS entity expansion via `DtdInfosetReader`.

## Corpus & External Verification Notes

- This package ships **zero** copyrighted specifications, EDItEUR ONIX archives, NLM JATS/BITS DTD packages, Crossref/DataCite schema dumps, or external validation binaries. Built-in profiles are minimal clean-room synthetic rules; callers may supply licensed full schemas offline through `CoreXml.Catalogs`.
- **External verification pending:** The Crossref 5.5.0 release date and the PMC Style Checker version remain to be verified externally.
- This package depends only on `CoreXml.*` companion projects with zero external runtime NuGet packages.
