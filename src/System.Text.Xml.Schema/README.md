# System.Text.Xml.Schema

Streaming, bounded-memory, NativeAOT-compatible (`IsAotCompatible=true`) W3C XSD 1.0 schema compiler and validator built directly over `Utf8XmlReader`, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `System.Text.Xml` only

## Usage

```csharp
using System.Text.Xml.Schema;

XmlCompiledSchema schema = new XmlSchemaSet()
    .Add("urn:orders", xsdXml)
    .Compile();

XmlSchemaValidationResult result = schema.Validate(xmlString);
if (!result.IsValid)
{
    foreach (XmlSchemaValidationDiagnostic diag in result.Diagnostics)
    {
        Console.WriteLine($"{diag.Line}:{diag.Column} [{diag.ErrorCode}] {diag.Path}: {diag.Message}");
    }
}

// Asynchronous streaming validation over Stream or PipeReader:
XmlSchemaValidationResult asyncResult = await schema.ValidateAsync(pipeReader, cancellationToken: ct);
```

## Highlights

- Immutable, thread-safe compiled schemas (`XmlSchemaSet` -> `XmlCompiledSchema`, or `XmlCompiledSchema.Compile`) with secure-by-default loading (`XmlSchemaCompilationOptions.Resolver = null` performs zero file or network I/O; explicit `IXmlSchemaResolver` / `DictionaryXmlSchemaResolver` opt-in). Targets **W3C XSD 1.0** exclusively (no XSD 1.1 support).
- O(1)-state counting content-model engine supporting `sequence`, `choice`, `all`, `any`/`anyAttribute`, `group`/`attributeGroup`, `extension`/`restriction`, `substitutionGroup`, `xsi:type`, and `xsi:nil` without state-explosion DoS on large `maxOccurs`.
- Full XSD 1.0 built-in simple datatypes, facets (`pattern` via linear-time `RegexOptions.NonBacktracking`, `enumeration`, `min/maxInclusive/Exclusive`, `length`/`minLength`/`maxLength`, `whiteSpace`, `totalDigits`, `fractionDigits`), `list`, and `union`, with SIMD `Utf8LineTracker` (`AdvanceChunk`), `SplitAny` list/union parsing, pooled `BigInteger` parsing, pre-sized `xs:base64Binary` trailing-zero-bit checking (§3.2.16), normative XML NCName enforcement, and reduced schema-parser/validator allocations (`P28.7` / `P29.8`).
- Streaming identity constraints (`xs:key`, `xs:keyref`, `xs:unique`, `xs:ID`/`xs:IDREF`/`xs:IDREFS`) and structured diagnostics (`XmlSchemaValidationDiagnostic`: line/column, byte offset, XPath-like path, error code, rule violation).
- Synchronous (`ReadOnlySpan<byte>`, `ReadOnlyMemory<byte>`, `string`, `Stream`, `ref Utf8XmlReader`) and asynchronous (`Stream`, `PipeReader`) validation across `net10.0` and `net11.0`.

## Documentation

- [XSD Profiles](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/XSD-PROFILES.md)
- [Feature Guide](https://github.com/ChaseDRedmon/System.Text.Xml/blob/main/docs/FEATURE-GUIDE.md)
- [Repository](https://github.com/ChaseDRedmon/System.Text.Xml)
