# BCL `System.Xml` / `System.Private.Xml` Parity Triage Ledger

`tests/System.Text.Xml.BclParity.Tests` is an isolated edge-case parity harness modeled on classic `dotnet/runtime` `System.Private.Xml` (`XmlSerializer` and `System.Xml.RW.XmlReader`) scenarios. It runs differential checks across `System.Text.Xml` Reflection, Roslyn Source Generation, 1-byte `PipeReader` streaming, `CoreXmlReader`, `Utf8XmlReader`, and in-box `System.Xml` (which is used solely as a test oracle — BCL consolidation verified zero `System.Xml` or `SignedXml` runtime delegations remain in `src/`).

Every finding or behavioral difference is triaged into one of three explicit buckets below. For how `DIV-01`..`DIV-10` factor into long-term compatibility policy, see [BACKLOG-AND-NEXT-STEPS.md](BACKLOG-AND-NEXT-STEPS.md).

---

## Bucket 1: Real Bugs & Parity Gaps (Fixed + Permanent Regressions)

| ID | Discovery | Root Cause | Fix & Regression Test |
| --- | --- | --- | --- |
| **BP-01** | `[System.Xml.Serialization.XmlTextAttribute]` honored by Reflection, silently ignored by Source Generation | `PropertyFacts.Build` in `src/System.Text.Xml.SourceGeneration/Specs/ModelFactsCache.cs` checked only `System.Text.Xml.Serialization.XmlTextAttribute` and omitted `IsBclXmlSerializationAttr(cls, "XmlTextAttribute")`, even though `ReflectionXmlTypeInfoResolver.MixedContent.cs` and `XmlSerializerGenerator.MixedContent.cs` both accepted the BCL attribute. Reflection emitted element text while SourceGen emitted a child `<BodyText>` element and threw `Unexpected text in an object element` on read. | Fixed `PropertyFacts.Build` in `src/System.Text.Xml.SourceGeneration/Specs/ModelFactsCache.cs`. Covered by `XmlSerializerBclEdgeCaseParityTests.UnprefixedAttributeUnderDefaultNamespace_And_XmlTextWithWhitespace_MatchBcl` and `XmlAttribute_RawWhitespaceNormalizationVsCharacterReference_MatchesXmlSpecAndBcl`. |

---

## Bucket 2: Out-of-Scope Legacy `System.Private.Xml` APIs (Cleanly Excluded)

The following legacy `System.Private.Xml` test areas are outside `System.Text.Xml`'s package contract and intentionally excluded from the parity harness:

- Mutable legacy DOM & query engines: `System.Xml.XmlDocument`, `XmlDataDocument`, `XPathNavigator` (use `System.Text.Xml.Dom.XmlDocument`, `System.Text.Xml.Nodes.XmlElementNode`, and `System.Text.Xml.XPath` instead).
- Legacy XSD / XSLT stacks: `XmlSchemaSet`, `XmlValidatingReader`, `XslCompiledTransform` (use `System.Text.Xml.Schema` / `System.Text.Xml.Schematron` where applicable).
- Legacy RPC/SOAP-encoded & dynamic override reflection importers: `XmlAttributeOverrides`, `SoapReflectionImporter`, `SoapAttributes`, `OperationFormatUse.Encoded`, `OperationFormatStyle.Rpc`.
- Legacy permissive reader/resolver APIs: `XmlTextReader`, `XmlUrlResolver`, `XmlReaderSettings.CheckCharacters = false`, `XmlWriterSettings.CheckCharacters = false`.

---

## Bucket 3: Intentional Security & Specification Divergences (Do Not Weaken)

All entries below have explicit regression proofs in `tests/System.Text.Xml.BclParity.Tests/IntentionalDivergenceAndExclusionTests.cs`.

| ID | Legacy `System.Xml` Behavior | `System.Text.Xml` Behavior | Rationale |
| --- | --- | --- | --- |
| **DIV-01** | `DtdProcessing.Parse` permits DTD processing when opted in (legacy `XmlTextReader` defaulted to parsing DTDs). | `XmlSerializerOptions.AllowDtd == false` by default; `Utf8XmlReader` always fails closed with `XmlProcessingFailureKind.DtdProhibited`. | Secure-by-default XXE and DTD DoS prevention. |
| **DIV-02** | `XmlUrlResolver` fetches external DTD subsets and external entities when enabled. | External DTDs and external entities are refused even when `AllowDtd == true` unless an explicit bounded `ExternalDtdResolver` is supplied. | Prevents SSRF / XXE file disclosure on opt-in internal DTD usage. |
| **DIV-03** | `XmlReader.Create(Stream)` accepts a UTF-16LE BOM (`FF FE`) + UTF-16LE XML declaration claiming `encoding="utf-8"` followed by UTF-8 payload bytes by switching decoders mid-stream. | Rejects wide-BOM / XML declaration encoding contradictions across reader, sync, async, and sequence routes. | Strict XML Appendix F encoding validation prevents parser-differential smuggling. |
| **DIV-04** | Default `XmlReaderSettings` has unbounded `MaxCharactersInDocument = 0` and no element depth limit. | Bounded defaults (`MaxDepth = 64`, `MaxCharactersInDocument = 16 MiB`, `MaxCharactersFromEntities = 1 MiB`) stop deep nesting and Billion Laughs by default. | DoS resilience out of the box. |
| **DIV-05** | `XmlWriterSettings { CheckCharacters = false }` permits emitting illegal XML 1.0 control characters (`&#x1;`) and unpaired surrogates. | Strictly enforces XML 1.0 §2.2 character validity on serialize and deserialize. | Prevents malformed XML generation and downstream parser confusion. |
| **DIV-06** | Legacy byte readers transparently decode arbitrary UTF-16 inputs. | `Utf8XmlReader` is strictly UTF-8 and throws `NotSupportedException` on UTF-16 BOMs (use `CoreXmlReader` / `XmlSerializer` for UTF-16). | Clear UTF-8 token API contract matching `Utf8JsonReader`. |
| **DIV-07** | `System.Xml.Serialization.XmlSerializer.Deserialize(TextReader)` strips pure-whitespace element content (`"   \t  "`) to `""` unless `xml:space="preserve"` is present. | Preserves exact whitespace string values across Reflection, SourceGen, and `PipeReader`. | Lossless string round-tripping without silent data corruption. |
| **DIV-08** | BCL `XmlSerializer` returns `""` for `<Prop xsi:nil="true"/>` on `string` unless `[XmlElement(IsNullable = true)]` is declared. | Honors `xsi:nil="true"` / `"1"` as `null` on nullable reference types and strictly rejects child elements or non-whitespace text inside a nil element. | Consistent XML Schema §2.6.2 `xsi:nil` semantics and `System.Text.Json` null-handling parity. |
| **DIV-09** | BCL `XmlSerializer` inherits `[XmlRoot(Namespace = "...")]` onto unattributed child elements (`elementFormDefault="qualified"`). | Keeps unattributed child elements unqualified (`xmlns=""`) unless the member specifies a namespace. | Explicit per-member namespace contract matching STX metadata and source generation. |
| **DIV-10** | BCL `XmlSerializer` uses XSD primitive root names (`<string>`, `<int>`) and reads `[System.Xml.Serialization.XmlRoot]` directly on root classes. | Uses CLR type root names (`<String>`, `<Int32>`) and `[System.Text.Xml.Serialization.XmlRoot]` on root types (while honoring BCL `[XmlArray]`, `[XmlArrayItem]`, `[XmlChoiceIdentifier]`, `[XmlEnum]`, `[XmlText]`, and `[XmlNamespaceDeclarations]` member attributes). | Clean STX type naming conventions without requiring `System.Xml` attributes on root models. |
