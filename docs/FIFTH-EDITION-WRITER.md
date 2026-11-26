# Finite Fifth Edition writer bridge

`System.Text.Xml.Experimental.Reader.FifthEditionXmlWriter` is an internal,
synchronous, namespace-free `System.Xml.XmlWriter` bridge over a borrowed
`IBufferWriter<byte>`:

```csharp
new FifthEditionXmlWriter(sink,
    maxDepth: 64, maxNameLength: 256, maxAttributes: 64,
    maxDocumentBytes: 1048576);
```

The assigned finite contract admits Fifth Edition NCNames, including additional
BMP and supplementary name characters, for elements and attributes. Spelling is
preserved, without normalization or case folding. This is not native
`XmlConvert` name validation: native rejection of a supplementary name is a
negative control, not an oracle that the name is invalid XML.

## Exercised surface

- Start elements, ordinary end elements and explicit full end elements; one root.
- Attributes, including multiple `WriteString` fragments between
  `WriteStartAttribute` and `WriteEndAttribute`; character data via `WriteString`.
- UTF-8 bytes without a BOM, escaped markup, and character references preserving
  carriage returns and attribute whitespace. Invalid XML characters and malformed
  UTF-16 are rejected, not replaced.
- Empty prefixes/namespaces only. Nonempty prefixes or namespace URIs, colonized
  local names, namespace declarations and namespaced qualified names reject.
  Raw XML is not an escape hatch.
- Finite depth, name length, attribute-count and emitted-document-byte budgets.
  Constructor arguments must be positive and the sink non-null. Byte accounting
  includes UTF-8 multibyte output and markup, not just input character counts.
- Terminal error/closed write states; no subsequent output after a rejected
  operation. `Flush` and `Close` do not dispose the borrowed sink. Repeated flush
  of a completed document does not duplicate bytes; close is idempotent.

`tests/System.Text.Xml.Tests/FifthEditionXmlWriterTests.cs` specifies literal
wire bytes independently of any writer implementation. It parses the actual
output using `CandidateXmlReader` with one-character buffering and
`Utf8XmlReader` at every byte split, checking element/attribute spelling and
values. Empty and full end tags have separate literal expectations. Negative
cases cover names, values, namespace misuse, raw writes, structural errors and
budget excess.

## Evidence and limits

This is a source-only test/document assignment. The production writer was absent
from this assignment's base tree; these tests require integration with that
implementation and fresh source review before the coordinator-authorized SDK
gate. No compilation or execution result is claimed here. In particular, exact
wire formatting and failure-state expectations remain acceptance assertions,
not observations of a running writer.

This finite bridge does not establish a replacement serializer backend,
whole-library Fifth Edition support, complete `XmlWriter` parity, namespace or
DTD support, XML certification, async/streaming transport guarantees, performance
or general AOT safety. Native serializer, metadata, generator, converter and DOM
name-validation boundaries remain separate. Existing reader/token test oracles
are unchanged. See [PLAN](PLAN.md), [FEATURES](FEATURES.md),
[NEXT-DESIGN-STAGE](NEXT-DESIGN-STAGE.md) and [VERIFICATION](VERIFICATION.md) for
broader scope and evidence gates.
