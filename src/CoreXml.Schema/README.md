# CoreXml.Schema

> **Package Tier:** **Core Tier** (pre-1.0) — primary general-purpose package prioritized for API stability, performance, and cross-stack parity. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Streaming, bounded-memory, NativeAOT-compatible (`IsAotCompatible=true`) W3C XSD 1.0 schema compiler and validator built directly over `Utf8XmlReader`, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml` only

## Usage

```csharp
using CoreXml.Schema;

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

- Immutable, thread-safe compiled schemas (`XmlSchemaSet` -> `XmlCompiledSchema`, or `XmlCompiledSchema.Compile`) with fail-closed default loading (`XmlSchemaCompilationOptions.Resolver = null` performs zero file or network I/O; explicit `IXmlSchemaResolver` / `DictionaryXmlSchemaResolver` opt-in). Targets **W3C XSD 1.0** exclusively (no XSD 1.1 support).
- O(1)-state counting content-model engine supporting `sequence`, `choice`, `all`, `any`/`anyAttribute`, `group`/`attributeGroup`, `extension`/`restriction`, `substitutionGroup`, `xsi:type`, and `xsi:nil` without state-explosion DoS on large `maxOccurs`.
- Full XSD 1.0 built-in simple datatypes (including public `XmlSchemaDuration` promoted in `0.2.0`), facets (`pattern` via linear-time `RegexOptions.NonBacktracking`, `enumeration`, `min/maxInclusive/Exclusive`, `length`/`minLength`/`maxLength`, `whiteSpace`, `totalDigits`, `fractionDigits`), `list`, and `union`, with unified SIMD `Utf8LineTracker` (`AdvanceChunk`), `SplitAny` list/union parsing, pooled `BigInteger` parsing, pre-sized `xs:base64Binary` trailing-zero-bit checking (§3.2.16), normative XML NCName enforcement, and reduced schema-parser/validator allocations. Strong-name signed (`PublicKeyToken=cb1b1974a756f606`) with zero `unsafe` blocks.
- Streaming identity constraints (`xs:key`, `xs:keyref`, `xs:unique`, `xs:ID`/`xs:IDREF`/`xs:IDREFS`) and structured diagnostics (`XmlSchemaValidationDiagnostic`: line/column, byte offset, XPath-like path, error code, rule violation).
- Synchronous (`ReadOnlySpan<byte>`, `ReadOnlyMemory<byte>`, `string`, `Stream`, `ref Utf8XmlReader`) and asynchronous (`Stream`, `PipeReader`) validation across `net10.0` and `net11.0`.

## Documentation

- [Conformance & Boundaries](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/CONFORMANCE.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
