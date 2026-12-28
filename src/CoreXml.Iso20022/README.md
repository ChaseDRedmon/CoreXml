# CoreXml.Iso20022

> **Package Tier:** **Preview Domain Vertical Companion** (pre-1.0) — bounded industry-format companion tested against synthetic in-repo fixtures; external conformance suites are unbundled. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Streaming, bounded-memory, NativeAOT-compatible (`IsAotCompatible=true`) ISO 20022 companion package built exclusively on `CoreXml`, `CoreXml.Catalogs`, `CoreXml.Cryptography`, and `CoreXml.Schema` for `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Catalogs`, `CoreXml.Cryptography`, `CoreXml.Schema` only (zero `System.Xml.*`, zero `SignedXml`, zero external NuGet runtime dependencies)

## Highlights

- **Streaming Envelope Reader & Writer (`Iso20022EnvelopeReader`, `Iso20022EnvelopeWriter`):** Streams `Utf8XmlReader` / `Utf8XmlWriter` over ISO 20022 Business Message envelopes pairing `<AppHdr>` (`head.001.001.02`, `.03`, `.04`) with `<Document>` (`pain`, `pacs`, `camt`, `sese`, `seev`). Validates multi-MB batches in bounded memory without materializing a DOM.
- **Strict UTF-8 No-BOM Enforcement:** Rejects UTF-8 BOM (`EF BB BF`), UTF-16/UTF-32 BOMs, and non-UTF-8 XML encoding declarations fail-closed.
- **Critical Element Hardening:** Rejects XML comments and processing instructions inside critical identifier, amount, currency, BIC, IBAN, and date/time elements (`BizMsgIdr`, `MsgDefIdr`, `BICFI`, `Ccy`, `InstdAmt`, `IntrBkSttlmAmt`, `IBAN`, and others) fail-closed. Rejects DTDs everywhere.
- **Exact Decimal & Timezone Validation (`Iso20022DecimalValidator`, `Iso20022DateTimeValidator`):** Pure lexical `xs:decimal` validation with zero binary `float`/`double` rounding (rejects scientific notation, `NaN`, `INF`, excessive total digits, and currency minor-unit mismatches such as `JPY 10.5` or `EUR 10.123`). Mandatory timezone (`Z` or `+/-HH:MM`) validation normalized cleanly to UTC `DateTimeOffset`.
- **FIN-X & Extended UTF-8 Character Sets (`Iso20022CharsetValidator`):** Enforces restricted ASCII `FinX` (with optional CR/LF for multiline address fields) and CBPR+ `ExtendedUtf8` (rejecting C0/C1 controls, emojis/non-BMP symbols, unpaired surrogates, private-use, and unassigned code points) without leaking sensitive payload content in error messages.
- **Offline Immutable Code Lists (`Iso20022CodeListProvider`, `Iso20022CodeListBuilder`):** Decouples rolling ISO 4217 currency minor units and ISO 20022 external code lists (`ExternalPurpose1Code`, `ExternalCategoryPurpose1Code`, `ExternalChargeType1Code`, `ExternalReturnReason1Code`, `ExternalClearingSystemIdentification1Code`) from compiled XSD versions with zero network I/O.
- **Offline XSD 1.0 Compilation & Validation (`Iso20022CatalogSchemaCompiler`):** Compiles multi-file ISO 20022 XSD 1.0 graphs (`head.001`, `pain`/`pacs`/`camt`, shared type libraries) strictly through `CoreXml.Catalogs.CatalogSchemaResolver` with zero network I/O and zero direct filesystem bypass. Provides `CompileFromCatalogDirectory` (jailed to a root directory with per-segment symlink verification), `CompileFromCatalog`, and `CompileFromVirtualCatalog` (zero filesystem access). Existing `XmlCompiledSchema` / `IXmlSchemaResolver` (such as `DictionaryXmlSchemaResolver`) workflows remain fully supported.
- **HMAC Local Authentication (`Iso20022LauAuthenticator`):** HMAC-SHA256 (default), HMAC-SHA384, and HMAC-SHA512 over exact or canonical envelope bytes backed by `XmlHmacLauAuthenticator` (`CryptographicOperations.FixedTimeEquals`). Rejects SHA-1/HMAC-SHA1/MD5 URIs, short keys, and truncated/extended/mutated tags fail-closed.
- **XSW-Safe Dual-Reference XMLDSig (`Iso20022SignatureProfile`, `Iso20022Signer`, `Iso20022Verifier`):** Dual-reference XMLDSig (Exc-C14N 1.0 or C14N 1.1; RSA-SHA256/384/512, RSA-PSS, ECDSA-SHA256/384/512) binding both `<AppHdr>` and `<Document>` with unique `Id` attributes, strict envelope slot verification, `MsgDefIdr`/namespace cross-checking, unsigned `<Document>` injection detection, and BAH-Document swap (XSW) rejection. Consumers receive only strictly verified canonical slices.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
- [Cryptography Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CRYPTOGRAPHY.md)
- [Conformance & Boundaries](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CONFORMANCE.md)
