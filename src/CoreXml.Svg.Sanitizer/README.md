# CoreXml.Svg.Sanitizer

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Streaming, fail-closed, NativeAOT-compatible SVG sanitizer built directly on `Utf8XmlReader` and `Utf8XmlWriter` with zero `System.Xml` runtime dependency.

## Key Properties

- **Fail-closed parsing**: Rejects `<!DOCTYPE>` declarations, external entities, malformed XML, invalid UTF-8, BOM contradictions, non-SVG root elements, and duplicate `id` collisions with typed `SvgSanitizationException` failures.
- **Strict allowlist**: Permits safe SVG 1.1 (2e) and SVG 2 elements, attributes, and CSS properties while dropping `<script>`, `<foreignObject>`, SMIL animation elements, event handlers (`on*`), `<?xml-stylesheet?>`, processing instructions, and comments cleanly without hoisting child text.
- **URI and CSS hardening**: Inspects entity-decoded values, blocks `javascript:`, `vbscript:`, `data:text/html`, `data:image/svg+xml`, external/protocol-relative URIs, backslash smuggling, `@import`, `expression()`, `behavior`, `-moz-binding`, and external `url(...)` references.
- **`<use>` DAG protection**: Tracks `id` and `<use>` (`href` and `xlink:href`) reference graphs to reject cycles and exponential DAG expansion bombs fail-closed.
- **Single re-serialization path**: Emits output exclusively through `Utf8XmlWriter` after validation completes.
