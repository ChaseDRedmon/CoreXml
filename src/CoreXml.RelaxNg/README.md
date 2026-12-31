# CoreXml.RelaxNg

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

Streaming, bounded-memory, NativeAOT-compatible (`IsAotCompatible=true`) ISO/IEC 19757-2 RELAX NG (XML `.rng` and Compact `.rnc` syntax) schema compiler and validator, plus ISO/IEC 19757-4 NVDL multi-namespace dispatcher, built directly over `Utf8XmlReader`, `CoreXml.Catalogs`, `CoreXml.Schema`, and `CoreXml.Schematron`, targeting `net10.0` and `net11.0`.

## Requirements & Dependencies

- **Target Frameworks:** `net10.0`, `net11.0`
- **Runtime Dependencies:** `CoreXml`, `CoreXml.Catalogs`, `CoreXml.Schema`, and `CoreXml.Schematron`

## Usage

```csharp
using CoreXml.RelaxNg;
using CoreXml.RelaxNg.Nvdl;

// Compile RELAX NG XML (.rng) or Compact (.rnc) syntax (Auto detects by content):
RelaxNgSchema schema = RelaxNgSchema.Compile(schemaText, RelaxNgSyntax.Auto);
RelaxNgValidationResult result = schema.Validate(xmlBytes);

// Opt-in a:defaultValue infoset annotation reporting (e.g. DITA 2.0 @class / @specializations):
RelaxNgValidationResult annotated = schema.Validate(
    xmlBytes,
    new RelaxNgValidationOptions { CollectInfosetAnnotations = true });

// Multi-namespace compound document dispatch with NVDL:
NvdlSchema nvdl = NvdlSchema.Compile(
    nvdlXml,
    new NvdlCompilationOptions { ResourceResolver = resolver });
NvdlValidationResult nvdlResult = await nvdl.ValidateAsync(pipeReader, cancellationToken: ct);
```

## Highlights

- Immutable, thread-safe compiled RELAX NG schemas supporting both XML syntax (`http://relaxng.org/ns/structure/1.0`) and Compact syntax (ISO/IEC 19757-2 Annex C) compiled into a single canonical grammar AST.
- Fail-closed default resolution (`ResourceResolver = null` performs zero ambient filesystem or network I/O) with explicit allowlisted `IRelaxNgResourceResolver`, `DictionaryRelaxNgResourceResolver`, and OASIS catalog-backed `CatalogRelaxNgResourceResolver` (fail-closed on `NotMapped` and `MappedNotFound`, propagating `XmlCatalogException` policy/cycle failures), cyclic reference detection, and include depth/document/byte quotas.
- Hash-consed Brzozowski derivative engine streaming synchronously (`ReadOnlySpan<byte>`, `ReadOnlyMemory<byte>`, `string`, `Stream`, `ref Utf8XmlReader`) and asynchronously (`Stream`, `PipeReader`) with strict `MaxActiveDerivativeStates`, `MaxDerivativeSteps` (charged on uncached transitions and branching/combinator work; memoized tag-transition hits are bounded by `MaxActiveDerivativeStates`), `MaxDepth`, `MaxDocumentBytes`, `MaxDiagnostics`, and `CancellationToken` bounds.
- Built-in RELAX NG datatypes (`string`, `token`) and W3C XSD datatypes (`http://www.w3.org/2001/XMLSchema-datatypes`) with linear-time `RegexOptions.NonBacktracking | RegexOptions.CultureInvariant` pattern enforcement that fails closed on unsupported constructs.
- Compile-time ISO/IEC 19757-2 §7 restriction checks, optional ambiguity warnings (`CompileDiagnostics`), and opt-in `a:defaultValue` infoset annotation reporting.
- ISO/IEC 19757-4 NVDL dispatcher partitioning element and attribute namespace sections with `<allow>`, `<reject>`, `<attach>`, `<unwrap>`, `<attachPlaceholder>`, `<context>`, and `useMode`, dispatching simultaneously to RELAX NG (`.rng` / `.rnc`), XSD 1.0, and ISO Schematron. Note: NVDL section partitioning buffers the input document into pooled memory bounded by `MaxDocumentBytes` and parses it via `XmlDocument` (with per-section and cumulative projected byte limits), whereas standalone `RelaxNgSchema` validates in a streaming token-by-token pass over `Utf8XmlReader`.

## Documentation

- [Repository](https://github.com/ChaseDRedmon/CoreXml)
