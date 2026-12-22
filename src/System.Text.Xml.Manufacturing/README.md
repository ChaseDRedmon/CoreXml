# System.Text.Xml.Manufacturing

Streaming, bounded-heap, NativeAOT-compatible (`IsAotCompatible=true`) manufacturing XML companion library built directly on `System.Text.Xml`, `System.Text.Xml.Packaging.Zip`, and `System.Text.Xml.Catalogs`, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml`, `System.Text.Xml.Packaging.Zip`, and `System.Text.Xml.Catalogs` (zero `System.Xml` DOM/Reader/XPath/XSLT or third-party runtime dependencies).

## Capabilities

- **STEP-XML AP242 (`StepXmlReader`):** Streaming `<uos>` parser over `.stpx` and `.stpxz` (`XmlZipPackageReader` bomb/ratio/zip-slip/duplicate/symlink guarded), backed by a spill-to-disk hash-partitioned `id`/`ref` graph index (`StepXmlIndex`) that cleans up temporary spill files deterministically on `Dispose()`, with cyclic `ref` and diamond-DAG amplification guards.
- **IPC-2581 Rev B/C (`Ipc2581Reader`):** Bounded-heap streaming reader capable of processing `>500 MiB` BOM, stackup, netlist, and Rev B/C DFX measurement deltas with safe partial-read sliding-buffer token handling.
- **QIF 3.0 (`QifDocumentReader`):** Streaming QIF 3.0 reader with strict exact-decimal validation (failing closed beyond 28 significant digits or scale 28 instead of rounding silently), safe date/UUID parsing, DTD refusal, and privacy-safe diagnostics.
- **Privacy-Safe Diagnostics:** Enabled by default. Exceptions and diagnostics never emit raw XML snippets, local filesystem paths, temp spill paths, external URLs, or unsanitized inner exceptions.

## Open External Verifications & Scope Exclusions

- **Open external verifications:** Exact STEP-XML AP242 `<uos>` namespace URI, S1000D Issue 6.0 exact filenames, ATA iSpec 2200 chapter-level XSD/DTD splits, and the final effective date of `MIL-STD-40051E` remain open external verifications; no paid ISO/IPC PDFs, commercial A4A/ATA DTDs, or ITAR/restricted MIL-STD manuals are bundled.
- **Out of scope:** XSLT/FOSI rendering and legacy SHA-1 downgrade compatibility are intentionally excluded.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURES.md)
