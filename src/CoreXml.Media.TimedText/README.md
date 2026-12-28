# CoreXml.Media.TimedText

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

AOT-compatible (`IsAotCompatible=true`) UTF-8 TTML parser, exact rational `Int128` timecode arithmetic (`23.976`, `29.97`, `59.94` drop/non-drop, `dropPAL`, `tickRate`), IMSC 1.1/1.2 Text and Image profile validator, EBU-TT-D validator, and bounded SMPTE-TT `<smpte:image>` Base64 reader targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` only (zero `System.Xml` APIs and zero external runtime NuGet packages)

## Features

- Exact rational `TtmlTimecode` backed by `Int128` numerator and denominator (never `float` or `double`), supporting offset metrics (`h`, `m`, `s`, `ms`, `f`, `t`), clock times, `frameRateMultiplier`, `tickRate`, `nonDrop`, `dropNTSC`, and `dropPAL` (W3C TTML even-minute non-multiple-of-20 frame drop rule).
- Streaming `Utf8XmlReader` parser (`TtmlDocument`) preserving `xml:space`, resolving `style` chains with cycle detection, and cascading `tts:*` styles across `region`, `body`, `div`, `p`, and inline `span` elements.
- `ImscProfileValidator` (IMSC 1.1/1.2 Text and Image profiles) enforcing zero external font fetches (no network or filesystem I/O).
- `EbuTtdValidator` checking EBU-TT-D media timebase, language, cell resolution, nesting, and reference integrity rules.
- `SmpteTtReader` decoding `<smpte:image>` Base64 payloads with strict per-image and aggregate byte caps.

## Standards Note

No licensed SMPTE XSDs or normative spec archives are vendored in this repository. Exact SMPTE ST 2052-1 reaffirmation year suffixes remain unverified against licensed specifications.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
