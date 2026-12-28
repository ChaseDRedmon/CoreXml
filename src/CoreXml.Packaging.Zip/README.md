# CoreXml.Packaging.Zip

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Bounded, NativeAOT-compatible ZIP and ECMA-376 Open Packaging Conventions (OPC) XML container reader and streaming writer built directly on `CoreXml` (`Utf8XmlReader`, `Utf8XmlStreamWriter`, `Utf8XmlWriter`, and `XmlDocument`).

## Highlights

- **Hardened ZIP Reader (`XmlZipPackageReader`)**: Validates raw central directory and local file headers; rejects path traversal (`..`), leading `/`, backslashes, Windows drive letters, control characters, duplicate and ASCII case-colliding entries, Unix symlink mode bits (`0xA000`), and nested archives by default.
- **Runtime Bomb Defenses (`XmlZipPackageLimits`)**: Enforces entry count, per-entry decompressed bytes, aggregate total bytes, and compression ratio caps dynamically while streaming — never trusting untrusted ZIP header lengths.
- **OCF / ODF / ASiC `mimetype`-first**: `ValidateStoredFirstEntry` verifies raw ZIP local file header offset `0`, compression method `0` (stored), zero extra-field length, and exact ASCII media type bytes. `XmlZipPackageWriter.WriteStoredFirstEntry` emits a spec-compliant stored entry `#0` with zero extra fields.
- **Zero Full-Part Buffering Streaming XML**: `XmlZipXmlPartWriter` wraps `Utf8XmlStreamWriter` with a bounded 64 KiB pooled output buffer streaming directly into deflate (or stored) streams. `XmlZipXmlPartReader` streams `Utf8XmlReader` over a sliding pooled buffer.
- **ECMA-376 OPC Profile (`OpcPackageReader`, `OpcPackageWriter`)**: Handles `[Content_Types].xml`, `_rels/.rels`, and per-part `_rels/*.rels` natively via `Utf8XmlReader`/`Utf8XmlWriter` (DTD prohibited). Fails closed on `TargetMode="External"` relationships and interleaved `[0].piece` parts by default.
- **Zero Extra Dependencies**: Depends only on `CoreXml` and BCL `System.IO.Compression`.
