# CoreXml.Media.Broadcast

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

AOT-compatible (`IsAotCompatible=true`), zero-reflection streaming UTF-8 contracts, readers, and writers for EBUCore v1.10, SMPTE ST 2021-4 BXF, and SCTE 224 (ESNI) built directly on `Utf8XmlReader` and `Utf8XmlWriter` targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` only (zero `System.Xml` APIs and zero external runtime NuGet packages)

## Features

- `EbuCoreCodec`: typed contracts and streaming UTF-8 reader/writer for EBUCore v1.10 (`ebuCoreMain`/`coreMetadata`).
- `BxfCodec`: typed contracts and streaming UTF-8 reader/writer for SMPTE ST 2021-4 BXF messages (schedule and as-run events).
- `Scte224Codec`: typed contracts and streaming UTF-8 reader/writer for SCTE 224 (ESNI) `Media`, `MediaPoint`, `MatchSignal`, `Audience`, and `Policy`.

## Standards Note

No copyrighted EBU, SMPTE, or SCTE specifications or XSDs are vendored in this repository. Minimal hand-authored synthetic fixtures are used for tests and benchmarks.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
