# System.Text.Xml.Schema

Streaming, bounded-memory, NativeAOT-compatible W3C XSD 1.0 schema compiler and validator built directly over `Utf8XmlReader`.

## Highlights

- Immutable, thread-safe compiled schemas (`XmlSchemaSet` -> `XmlCompiledSchema`) with secure-by-default loading (`Resolver = null` performs zero file or network I/O; explicit `IXmlSchemaResolver` / `DictionaryXmlSchemaResolver` opt-in).
- O(1)-state counting content-model engine supporting `sequence`, `choice`, `all`, `any`/`anyAttribute`, `group`/`attributeGroup`, `extension`/`restriction`, `substitutionGroup`, `xsi:type`, and `xsi:nil` without state-explosion DoS on large `maxOccurs`.
- Full XSD 1.0 built-in simple datatypes, facets (`pattern` via linear-time `RegexOptions.NonBacktracking`, `enumeration`, `min/maxInclusive/Exclusive`, `length`/`minLength`/`maxLength`, `whiteSpace`, `totalDigits`, `fractionDigits`), `list`, and `union`.
- Streaming identity constraints (`xs:key`, `xs:keyref`, `xs:unique`, `xs:ID`/`xs:IDREF`/`xs:IDREFS`) and structured diagnostics (line/column, XPath-like path, rule violation).
- Synchronous (`ReadOnlySpan<byte>`, `string`, `Stream`, `ref Utf8XmlReader`) and asynchronous (`Stream`, `PipeReader`) validation across `.NET 10` and `.NET 11`.
