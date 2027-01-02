# XML Conformance Status & Compatibility Boundaries

`XmlSerializer`, `Utf8XmlReader` / `Utf8XmlWriter` / `Utf8XmlStreamWriter`, and `CoreXml.Dom.XmlDocument` run on **`CoreXml`'s owned XML engines** (zero `System.Xml` / `SignedXml` runtime delegations). Both **XML 1.0 (Fourth & Fifth Editions, `Xml10Edition`)** and **XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11`)** are supported, along with opt-in bounded external DTDs (`ExternalDtdResolver`), `EncodingProvider` encodings, `xml:id` / `xml:base`, and opt-in XInclude 1.0/1.1.

## Current Automated Conformance Coverage

- `tests/CoreXml.Conformance.Tests`: **159/159** per TFM (**318/318** across `net10.0` & `net11.0`).
- `tests/CoreXml.Corpus.Tests`: **1,126/1,126** per TFM (**2,252/2,252** across `net10.0` & `net11.0`) against the pinned W3C 20130923 XML Conformance Test Suite (`corpus/w3c-20130923/xmlconf`), covering XML 1.0 Fourth/Fifth Edition syntax, validity originals, namespace round-trips, Second Canonical Form `OUTPUT` comparisons, and diagnostic transport-parity checks.
- `tests/CoreXml.Tests` (**11,558** across `net10.0` & `net11.0`), `tests/CoreXml.Serialization.Tests` (**6,357** across `net10.0` & `net11.0`), and `tests/CoreXml.SourceGeneration.Tests` (**3,924** across `net10.0` & `net11.0`): all running on **NUnit 5 + Shouldly + native Microsoft.Testing.Platform (MTP)** across **59 active test suites**.
- `tests/CoreXml.Interop.Tests` (**22/22** per TFM, **44/44** across `net10.0` & `net11.0`): synthetic real-world interop parity suite covering Firely FHIR R4 SDK (`Hl7.Fhir.R4`), CoreWCF/WCF `DataContract`, ISO 20022, SAML 2.0, XMLDSig, and OpenXML (`#1452`).
- `tests/CoreXml.BclParity.Tests` (**35/35** per TFM): differential parity harness against in-box `System.Xml` (used solely as a test oracle).

These suites verify the documented profiles and bounded subsets below — they do not imply W3C/ISO certification, unrestricted DTD validity, or general NativeAOT safety.

## Specification & Companion Boundaries

- **`0.5.0` failure-path hardening & Tier-1 additions:** Comprehensive failure-path unwind zeroing, abort-and-scrub primitives (`FastUtf8Buffer.AbortAndDispose`, `XmlStreamBufferWriter.Abort`, `XmlPooledBufferWriter.MaxBytesExceeded`), `PrivacySafeDiagnostics`, fault-injection regression suites, and compile-time `CXMS006`–`CXMS010` analyzers across all 51 packages; Tier-1 `XmlElementNode` & pure concrete cyclic write fast paths; zero-cost `XmlTelemetry`/`CoreXmlAspNetCoreTelemetry`/`CoreXmlCoreWcfTelemetry`; and opt-in `CXMLG012` fast-path bailout diagnostic (`#1446`–`#1448`, `#1488`–`#1489`, `#1496`–`#1500`, `#1520`–`#1536`).
- **`0.4.0` security & interop hardening additions:** Centralized `ZeroingArrayPool` (`CryptographicOperations.ZeroMemory` before `ArrayPool<byte>.Return` / `ArrayPool<char>.Return`), public `XmlZeroingMemoryPool.Shared` for streaming pipelines, ephemeral AES-256-GCM `XmlEncryptedTempFile` disk spills, `Reset()` residual buffer zeroing, wire-value exception scrubbing (`CoreXmlOptions.IncludeDetailedErrorMessages = false`), fail-closed `X509ChainTrustPolicy` + offline DER CRL validation, unified `IXmlAsyncReplayCache` / `BoundedXmlReplayCache`, and `CoreXml.Interop.Tests` real-world synthetic parity (`#1452`, `#1457`–`#1467`, `#1474`).
- **`0.2.0` conformance & hardening additions:** Strict UTF-8/UTF-16/UTF-32 decoding with multi-BOM and transport-charset conflict rejection, XML 1.1 control-character and line-ending parity, NCR overflow/leading-zero rejection, canonical Base64 padding validation, writer-side CDATA/comment/PI breakout prevention, strict `xsd:dateTime`/`TimeOnly`/duration overflow checks via `XmlScalar.TryParseXsdDateTime` and `CoreXml.Schema.XmlSchemaDuration`, exponential retry backoff (`XmlStreamingRetryState`), and `RelaxNgCompiler` `SchemaCompileError` handling for bare undefined compact-syntax define references (`#1251`–`#1345`, `#1361`).

- **Default reader posture:** Secure, nonvalidating, namespace-aware (`AllowDtd = false`, `ExternalDtdResolver = null`, `MaxDepth = 64`, `MaxCharactersInDocument = 16 MiB`, `MaxCharactersFromEntities = 1 MiB`).
- **XML 1.0 & XML 1.1:** `Xml10Edition.Fourth` / `Fifth` (default `Fifth`) and `XmlVersion.Xml10` / `Xml11` (Namespaces 1.1) are selectable. Strict UTF-8/UTF-16 validation rejects unpaired surrogates, illegal C0 controls, overlong encodings, and BOM/encoding declaration contradictions (including appendix F unmarked wide signatures).
- **External DTDs & DTD Infoset:** External DTD subsets and external entities remain disabled by default. Core opt-in uses `XmlSerializerOptions.ExternalDtdResolver` + `XmlExternalDtdLimits`; the optional `CoreXml.DtdInfoset` package provides an opt-in, catalog-jailed DTD Infoset adapter (DITA defaults, `NDATA`/`NOTATION`, allowlisted MathML/JATS entities) without weakening core defaults.
- **Schema & query companions:** `CoreXml.Schema` covers streaming **W3C XSD 1.0** (XSD 1.1 `#965` remains deferred); core `XmlSchemaProjection.Export` covers flat single-namespace write contracts only. `CoreXml.XPath` covers bounded XPath 1.0; `CoreXml.XPath2` covers bounded XPath 2.0 (+ opt-in 3.1 subset) and Schematron `xpath2`/`xpath3` binding (`xslt2`/`xslt3` fail closed); `CoreXml.RelaxNg` covers ISO/IEC 19757-2 RELAX NG (`.rng`/`.rnc`) and Part 4 NVDL with fail-closed catalog resolution.
- **Industry vertical companions:** The 23 industry packages (financial, gov/legal/tax, enterprise/B2B, publishing, aerospace/manufacturing, geospatial, media/broadcast, and build/localization tooling) ship minimal synthetic in-repo fixtures with zero vendored paid or restricted specs/schemas. Verification against external conformance suites (XII, OpenPeppol/KoSIT, EPUBCheck 5.4.0, OGC TEAM Engine, INSPIRE Validator, DASH-IF, `wpt`, `jing-trang`, S1000D Bike) remains separate and unbundled.

## W3C 20130923 Corpus Setup & Reproduction

The W3C XML Conformance Test Suite archive (`xmlts20130923.zip`, SHA-256 `f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb`) is gitignored and **not** vendored in this repository (contributor notices include Sun, OASIS, IBM, James Clark, and Edinburgh material; [suite source](https://www.w3.org/XML/Test/)).

Stage the pinned archive once locally using the Rust workflow CLI (`curl` required; verifies SHA-256 and rejects unsafe archive entries/symlinks):

```sh
cargo build --locked --release --manifest-path tools/stx-workflow/Cargo.toml
mkdir -p artifacts
tools/stx-workflow/target/release/stx-workflow --root "$(mktemp -d)" fetch-conformance \
  --keep-archive "$PWD/artifacts/w3c-20130923.zip"
```

Or reuse a single shared extraction at `corpus/w3c-20130923/xmlconf` (adjacent to `corpus/w3c-20130923/original.zip`) via `STX_XML5_CORPUS_ROOT`:

```sh
STX_XML5_CORPUS_ROOT="$PWD/corpus/w3c-20130923/xmlconf" \
  dotnet test --project tests/CoreXml.Corpus.Tests/CoreXml.Corpus.Tests.csproj -c Release
```

For external bin/obj output directories, also set `STX_XML_TEST_SOURCE_ROOT` to the absolute checkout path so tests locate the tracked corpus pins and path overlay under [`tools/XmlConformance/overlays/`](../tools/XmlConformance/overlays/) (`candidate-name-corpus-pins.json`, `conformance-step2-summary.json`, and `w3c-20130923-paths.json`). Missing fixture data fails explicitly rather than silently skipping corpus checks.

### Running the `XmlConformance` CLI

```sh
dotnet build CoreXml.slnx -c Release
dotnet run --project tools/XmlConformance -c Release --no-build -- \
  corpus/w3c-20130923/xmlconf/xmlconf.xml artifacts/conformance-overlay.json \
  --overlay tools/XmlConformance/overlays/w3c-20130923-paths.json
```

Additional opt-in CLI modes (never modify downloaded corpus files; reports are exclusively created):
- `--canonical --case <exact-id> <OUTPUT|OUTPUT3> [--overlay ...]` — raw byte comparison against Second/Third Canonical Form expected files (4 MiB/file, 64 MiB aggregate).
- `--diagnostics --case <exact-id> [--transport-parity] [--overlay ...]` — diagnostic category attribution and 1/7-byte capped stream parity checks.
- **Historical pin context:** `tools/XmlConformance/overlays/w3c-20130923-paths.json` fixes upstream `xmlconf.xml`'s `eduni/namespaces/misc/` `xml:base` mismatch against the actual `eduni/misc/` files without editing the archive. `candidate-name-corpus-pins.json` and `conformance-step2-summary.json` pin the 313 Fifth-Edition name cases and historical baseline summary consumed by the in-process corpus tests.

### XSD Tool Verification Scope

`tools/XmlConformance` also includes a tool-only XSD 1.0 Second Edition pin check for `w3c/xsdtests@7bc3365c652a322f3d762021b3879eb92dae7e30` covering reviewed fixtures (`addA003`, `addA005`, `abstract00101m`), with external dependency graphs (`include`/`import`/`redefine`) disabled. It is a bounded fixture check, not a general W3C XSD suite runner.

## BCL `System.Xml` Parity and Intentional Divergences

`tests/CoreXml.BclParity.Tests` runs differential edge-case checks across `CoreXml` Reflection, Roslyn Source Generation, 1-byte `PipeReader` streaming, `CoreXmlReader`, `Utf8XmlReader`, and in-box `System.Xml` (test oracle only).

### Fixed Parity Bugs

| ID | Discovery | Root Cause | Fix & Regression Test |
| --- | --- | --- | --- |
| **BP-01** | `[System.Xml.Serialization.XmlTextAttribute]` honored by Reflection, silently ignored by Source Generation | `PropertyFacts.Build` in `src/CoreXml.SourceGeneration/Specs/ModelFactsCache.cs` checked only `CoreXml.Serialization.XmlTextAttribute` and omitted `IsBclXmlSerializationAttr(cls, "XmlTextAttribute")`. | Fixed `PropertyFacts.Build`. Covered by `XmlSerializerBclEdgeCaseParityTests.UnprefixedAttributeUnderDefaultNamespace_And_XmlTextWithWhitespace_MatchBcl` and `XmlAttribute_RawWhitespaceNormalizationVsCharacterReference_MatchesXmlSpecAndBcl`. |
| **BP-02** | `DataContract` collections of nullable value types (`int?[]`, `List<int?>`) emitted `ArrayOfint` instead of WCF's `ArrayOfNullableOfint` | `DataContractNaming` did not preserve the `NullableOf` wrapper prefix when computing `ArrayOf...` element names for `Nullable<T>` collection items. | Fixed `DataContract` nullable collection naming in `#1452` (PR `#1472`). Covered by `CoreXml.Interop.Tests` CoreWCF/WCF `DataContract` parity tests. |

### Excluded Legacy `System.Private.Xml` Scope

The following legacy `System.Private.Xml` areas are outside `CoreXml`'s package contract and intentionally excluded:

- Mutable legacy DOM & query engines: `System.Xml.XmlDocument`, `XmlDataDocument`, `XPathNavigator` (use `CoreXml.Dom.XmlDocument`, `CoreXml.Nodes.XmlElementNode`, and `CoreXml.XPath`).
- Legacy XSD / XSLT stacks: `XmlSchemaSet`, `XmlValidatingReader`, `XslCompiledTransform` (use `CoreXml.Schema` / `CoreXml.Schematron`).
- Legacy RPC/SOAP-encoded & dynamic override reflection importers: `XmlAttributeOverrides`, `SoapReflectionImporter`, `SoapAttributes`, `OperationFormatUse.Encoded`, `OperationFormatStyle.Rpc`.
- Legacy permissive reader/resolver APIs: `XmlTextReader`, `XmlUrlResolver`, `XmlReaderSettings.CheckCharacters = false`, `XmlWriterSettings.CheckCharacters = false`.

### Intentional Security & Specification Divergences (`DIV-01`–`DIV-10`)

All entries below have explicit regression proofs in [`tests/CoreXml.BclParity.Tests/IntentionalDivergenceAndExclusionTests.cs`](../tests/CoreXml.BclParity.Tests/IntentionalDivergenceAndExclusionTests.cs). Do not weaken them for legacy compatibility.

| ID | Legacy `System.Xml` Behavior | `CoreXml` Behavior | Rationale |
| --- | --- | --- | --- |
| **DIV-01** | `DtdProcessing.Parse` permits DTD processing when opted in (legacy `XmlTextReader` defaulted to parsing DTDs). | `XmlSerializerOptions.AllowDtd == false` by default; `Utf8XmlReader` always fails closed with `XmlProcessingFailureKind.DtdProhibited`. | Security-focused default posture against XXE and DTD DoS. |
| **DIV-02** | `XmlUrlResolver` fetches external DTD subsets and external entities when enabled. | External DTDs and external entities are refused even when `AllowDtd == true` unless an explicit bounded `ExternalDtdResolver` is supplied. | Prevents SSRF / XXE file disclosure on opt-in internal DTD usage. |
| **DIV-03** | `XmlReader.Create(Stream)` accepts a UTF-16LE BOM (`FF FE`) + UTF-16LE XML declaration claiming `encoding="utf-8"` followed by UTF-8 payload bytes by switching decoders mid-stream. | Rejects wide-BOM / XML declaration encoding contradictions across reader, sync, async, and sequence routes. | Strict XML Appendix F encoding validation prevents parser-differential smuggling. |
| **DIV-04** | Default `XmlReaderSettings` has unbounded `MaxCharactersInDocument = 0` and no element depth limit. | Bounded defaults (`MaxDepth = 64`, `MaxCharactersInDocument = 16 MiB`, `MaxCharactersFromEntities = 1 MiB`) stop deep nesting and Billion Laughs by default. | DoS resilience out of the box. |
| **DIV-05** | `XmlWriterSettings { CheckCharacters = false }` permits emitting illegal XML 1.0 control characters (`&#x1;`) and unpaired surrogates. | Strictly enforces XML 1.0 §2.2 character validity on serialize and deserialize. | Prevents malformed XML generation and downstream parser confusion. |
| **DIV-06** | Legacy byte readers transparently decode arbitrary UTF-16 inputs. | `Utf8XmlReader` is strictly UTF-8 and throws `NotSupportedException` on UTF-16 BOMs (use `CoreXmlReader` / `XmlSerializer` for UTF-16). | Clear UTF-8 token API contract matching `Utf8JsonReader`. |
| **DIV-07** | `System.Xml.Serialization.XmlSerializer.Deserialize(TextReader)` strips pure-whitespace element content (`"   \t  "`) to `""` unless `xml:space="preserve"` is present. | Preserves exact whitespace string values across Reflection, SourceGen, and `PipeReader`. | Lossless string round-tripping without silent data corruption. |
| **DIV-08** | BCL `XmlSerializer` returns `""` for `<Prop xsi:nil="true"/>` on `string` unless `[XmlElement(IsNullable = true)]` is declared. | Honors `xsi:nil="true"` / `"1"` as `null` on nullable reference types and strictly rejects child elements or non-whitespace text inside a nil element. | Consistent XML Schema §2.6.2 `xsi:nil` semantics and `System.Text.Json` null-handling parity. |
| **DIV-09** | BCL `XmlSerializer` inherits `[XmlRoot(Namespace = "...")]` onto unattributed child elements (`elementFormDefault="qualified"`). | Keeps unattributed child elements unqualified (`xmlns=""`) unless the member specifies a namespace. | Explicit per-member namespace contract matching STX metadata and source generation. |
| **DIV-10** | BCL `XmlSerializer` uses XSD primitive root names (`<string>`, `<int>`) and reads `[System.Xml.Serialization.XmlRoot]` directly on root classes. | Uses CLR type root names (`<String>`, `<Int32>`) and `[CoreXml.Serialization.XmlRoot]` on root types (while honoring BCL `[XmlArray]`, `[XmlArrayItem]`, `[XmlChoiceIdentifier]`, `[XmlEnum]`, `[XmlText]`, and `[XmlNamespaceDeclarations]` member attributes). | Clean STX type naming conventions without requiring `System.Xml` attributes on root models. |
