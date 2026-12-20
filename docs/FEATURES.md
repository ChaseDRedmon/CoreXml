# `System.Text.Json` → `System.Text.Xml` Feature Map

This document maps `System.Text.Json` capability areas to their current status in `System.Text.Xml`.
Measured performance and conformance evidence live in [PERFORMANCE.md](PERFORMANCE.md) and [CONFORMANCE.md](CONFORMANCE.md), and remaining open backlog items (provenance attestations, deferred gRPC/Protobuf bridges, deferred PQ/XAdES, and pre-`1.0` release gaps) are assessed in [BACKLOG-AND-NEXT-STEPS.md](BACKLOG-AND-NEXT-STEPS.md).

## Architecture Overview

The synchronous serializer supports reflection and generated contracts. The
async APIs accept streams and pipes. The [CoreWCF adapter](../src/System.Text.Xml.CoreWCF/README.md)
works with the framework's dictionary readers and writers. Select the appropriate
contract and [check the supported shapes](FEATURE-GUIDE.md) before changing a service.

## Capability Matrix

| `System.Text.Json` Area | `System.Text.Xml` Equivalent & Current Support | Status | References / Tracking |
| --- | --- | --- | --- |
| Core `Serialize` / `Deserialize` (generic & runtime `Type`) | `XmlSerializer` across `string`, `ReadOnlySpan<char>`, `byte[]`, `ReadOnlySpan<byte>`, `IBufferWriter<byte>`, `Stream`, `PipeReader`, `PipeWriter`, `CoreXmlReader`, and `CoreXmlWriter` (plus `XmlRootOverride`, `SerializeToNode<T>` / `XmlElementNode.Deserialize<T>` / `XmlElementView.Deserialize<T>`, and opt-in `IXmlSerializable` via `XmlSerializableConverterFactory`), with `XmlSerializerOptions`, `XmlSerializerContext`, and `XmlTypeInfo<T>` overloads. | Implemented | [GETTING-STARTED.md](GETTING-STARTED.md), [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| UTF-8 token APIs (`Utf8JsonReader` / `Utf8JsonWriter`) | `Utf8XmlReader` (`ref struct` multi-segment SIMD pull reader with `Utf8XmlReaderOptions`, `Utf8XmlReaderState`, `MaxNamespaceDeclarations`, `FragmentMode`, `{LocalName,Name,Prefix}ByteLength`, `TryCopy*To`, XML 1.0 4e/5e & XML 1.1), `Utf8XmlStartTag`, `Utf8XmlWriter` (`IBufferWriter<byte>`, `XmlWriterOptions` with `MaxNamespaceDeclarations` & `FragmentMode`, `Reset(...)`, `AddInheritedNamespace*`, validated `WriteRawUtf8`, and `XmlEncodedText`), `Utf8XmlStreamWriter` (`AddInheritedNamespace*`), `XmlPooledBufferWriter` (`MaxBytes`, `TryReadFrom*`), and `XmlPrefixedReadStream`. | Token APIs | [UTF8-TOKENS.md](UTF8-TOKENS.md) |
| Incremental async streaming & `IAsyncEnumerable<T>` | `SerializeAsyncEnumerable` and `DeserializeAsyncEnumerable` stream both scalar and complex items over `Stream` and `PipeWriter`/`PipeReader` in `WrappedDocument` and `0x1E` `FramedDocuments` modes, with `XmlSerializerOptions`, `XmlSerializerContext`, `XmlTypeInfo<T>`, `XmlRootOverride`, and `itemName` support, plus nested `IAsyncEnumerable<T>` on both async write and async read. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#async-bounded-profile) |
| Roslyn Source Generation (`[JsonSerializable]`) | `[XmlSerializable]`, `[XmlSourceGenerationOptions]`, `XmlSerializerContext` (`Context.Default`, frozen `Options`, typed `XmlTypeInfo<T>`, `TrySerialize`/`TryDeserialize` UTF-8 + `CoreXmlWriter`/`CoreXmlReader` fast paths, `[UnsafeAccessor]` inaccessible members/constructors, byref `in`/`ref`/`ref readonly`/`out` ctor parameters, opt-in `PreserveInitOnlyPropertyDefaults`, BCL member attribute parity, mixed-content & choice contracts, C# 15 union & closed-hierarchy/open-generic polymorphic source generation, `STXG001`–`STXG011` diagnostics). | Implemented | [GETTING-STARTED.md](GETTING-STARTED.md) |
| Roslyn Analyzers, Code Fixes & `System.Xml` Migration | 106 diagnostics (`STX1001`–`STX7016`) and 69 IDE / `dotnet format` code fixes (including `STXG*` generator fixes) spanning core, source gen, HTTP, ASP.NET Core, JSON/FHIR, Zstandard compression, CoreWCF + Security, Cryptography, XPath, XSD, and Schematron; bundled in `System.Text.Xml.nupkg` plus standalone `System.Text.Xml.Analyzers` package and `.editorconfig` migration presets. | Implemented | [analyzers/README.md](analyzers/README.md) |
| XML 1.0 (4e/5e) & XML 1.1 profiles | Selectable `Xml10Edition.Fourth` / `Xml10Edition.Fifth` and `XmlVersion.Xml10` / `XmlVersion.Xml11` (Namespaces 1.1), secure defaults (`AllowDtd = false`, external DTD/entity refusal unless opted in via `ExternalDtdResolver` + `XmlExternalDtdLimits`), `AllowAdditionalEncodings`/`EncodingProvider`, `MaxDepth`, `MaxCharactersInDocument`, `MaxCharactersFromEntities`, and strict UTF-8/UTF-16/surrogate validation. | Tested subsets | [CONFORMANCE.md](CONFORMANCE.md), [XML-EDITION-PROFILES.md](XML-EDITION-PROFILES.md), [DTD-VALIDATION-CONTROLS.md](DTD-VALIDATION-CONTROLS.md) |
| Contract attributes & XML shapes | `[XmlRoot]`, `[XmlElement]` (including `IsUnwrapped = true` repeated sibling collections), `[XmlAttribute]`, `[XmlText]` (including zero-copy `byte[]` Base64), `[XmlArray]`, `[XmlArrayItem]`, `[XmlChoiceIdentifier]`, `[XmlEnum]`, `[XmlNamespaceDeclarations]` (`XmlSerializerNamespaces`), `[DefaultValue]` (`ApplyDefaultValuesOnRead`), `[XmlIgnore]` (with `XmlIgnoreCondition`), `[XmlPropertyOrder]`, `[XmlRequired]`, `[XmlIncludeMember]`, `[XmlConstructor]`, `[XmlUnmappedMemberHandling]`, BCL `System.Xml.Serialization` member attribute parity, `XmlQualifiedName`, and typed ordered mixed-content DTOs (`XmlMixedContentInfo`). | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md), [BCL-PARITY-TRIAGE.md](BCL-PARITY-TRIAGE.md) |
| Formatting (`WriteIndented`, indent/newline controls) | `WriteIndented`, `IndentCharacter` (space/tab), `IndentSize` (`0`–`127`), `NewLine` (`LF`/`CRLF`) across runtime and generated defaults, preserving `xml:space="preserve"`, text/scalar/nil, and custom converter content. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Options, caching & metadata resolvers | Frozen `XmlSerializerOptions`, shared `XmlSerializerOptions.Default`, mutable copy constructor, `MakeReadOnly(bool)`, `GetTypeInfo`/`TryGetTypeInfo` (non-generic and strongly typed `GetTypeInfo<T>()`/`TryGetTypeInfo<T>`), `XmlTypeInfoResolver.Combine`, `WithAddedModifier`, and `EnableReflectionContractDiscovery` feature switch. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Naming policies & case sensitivity | `PropertyNameCaseInsensitive` (local member names), `XmlNamingPolicy` + built-in `CamelCase`, `PascalCase`, `SnakeCaseLower`/`Upper`, `KebabCaseLower`/`Upper`, `DictionaryKeyPolicy`, member and type policies, and `XmlKnownNamingPolicy` for generated defaults. | Implemented (subset) | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#contracts-and-mapping) |
| Null, default & directional ignore conditions | `xsi:nil`, `IgnoreNullValues`, `DefaultIgnoreCondition` (`Never`, `WhenWritingDefault`, `WhenWritingNull`), per-property `XmlIgnoreCondition` (`Always`, `WhenWriting`, `WhenReading`), and `XmlPropertyInfo.ShouldSerialize` predicates. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Constructors, `init`, `required`, & NRT annotations | Parameterless + automatic lone-public-constructor + `[XmlConstructor]` (public and attributed inaccessible) + `in`/`ref`/`ref readonly`/`out` parameters, optional parameter defaults, `init`-only and C# `required` properties (with `SetsRequiredMembers`, source-backed hierarchies, and opt-in `PreserveInitOnlyPropertyDefaults` seed preservation), `RespectRequiredConstructorParameters`, and `RespectNullableAnnotations`. | Implemented (subset) | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#constructors-initialization-and-required-members) |
| Primitives & BCL scalars | Owned invariant XML lexical conversions (`XmlScalar.TryParse{Int64,UInt64,DateTimeOffset}`, zero `XmlConvert` runtime calls) for primitives, `decimal`, `Half`, `Int128`/`UInt128`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Guid`, `Version`, enums, `XmlName.IsValidXmlChars`, `XmlWhitespace.{CharSearchValues,Utf8SearchValues,IsAllXmlWhitespace}`, `XmlEncoding.CountUtf16Chars`, and SIMD UTF-8 Base64 for `byte[]`/`Memory<byte>`/`ReadOnlyMemory<byte>`. Opt in to hexadecimal with `XmlHexBinary`. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Collections & immutable collections | `T[]`, `List<T>`, `IList<T>`/`ICollection<T>`/`IEnumerable<T>`/`IReadOnlyList<T>`/`IReadOnlyCollection<T>`, `Collection<T>`, `ObservableCollection<T>`, `HashSet<T>`/`ISet<T>`/`IReadOnlySet<T>`/`SortedSet<T>`, `Queue<T>`, `Stack<T>`, `LinkedList<T>`, `ConcurrentQueue<T>`, `ConcurrentStack<T>`, `ImmutableArray<T>`, `ImmutableList<T>`, `ImmutableHashSet<T>`, `ImmutableSortedSet<T>`, `ImmutableQueue<T>`, `ImmutableStack<T>`, and `IImmutable*` interfaces. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Dictionaries | String-keyed `Dictionary<string, T>`, `IDictionary<string, T>`, `IReadOnlyDictionary<string, T>`, `SortedDictionary<string, T>`, `SortedList<string, T>`, `ConcurrentDictionary<string, T>`, `ImmutableDictionary<string, T>`, `ImmutableSortedDictionary<string, T>`, and `IImmutableDictionary<string, T>` with `<Entry key="...">` representation and `DictionaryKeyPolicy`. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Custom converters & callbacks | `XmlConverter<T>`, `XmlConverterFactory` (cached per frozen options/type), and `IXmlOnSerializing` / `IXmlOnSerialized` / `IXmlOnDeserializing` / `IXmlOnDeserialized` lifecycle interfaces. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| HTTP, ASP.NET Core & CoreWCF integrations | `System.Net.Http.Xml` (`XmlContent`, `HttpClientXmlExtensions`, `HttpContentXmlExtensions`), `System.Text.Xml.AspNetCore` (`PipeReader`/`PipeWriter` MVC formatters), and `System.Text.Xml.CoreWCF` (`[UseSystemTextXml]` SOAP 1.1/1.2 with direct pooled `XmlDictionary*` bridge, `StxMtomMessageEncodingBindingElement`, `StxSoapFaultSerializer`, and `WsAddressingHeaders`). | Implemented (preview) | [System.Net.Http.Xml](../src/System.Net.Http.Xml/README.md), [System.Text.Xml.AspNetCore](../src/System.Text.Xml.AspNetCore/README.md), [System.Text.Xml.CoreWCF](../src/System.Text.Xml.CoreWCF/README.md) |
| Zstandard transport | Compress pipes and reuse immutable entry frames on .NET 11. | Optional package | [System.Text.Xml.Compression](../src/System.Text.Xml.Compression/README.md) |
| XML and JSON | Convert bounded inputs with an explicit contract or conventions. The ASP.NET Core bridge handles FHIR R4 directory messages. | Optional packages | [Converter](../src/System.Text.Xml.Json/README.md), [HTTP bridge](../src/System.Text.Xml.Json.AspNetCore/README.md) |
| XML Cryptography & SOAP Message Security | Streaming UTF-8 Exc-C14N 1.0 / Inclusive C14N 1.0 & C14N 1.1 (`Utf8Canonicalizer`), bounded preflight, XMLDSig 1.1 (enveloped, enveloping, detached, multi-reference, W3C XPath Filter 2.0 via `XmlDsigXPathFilter2Transform`, `XmlKeyInfoMatcher`), XML Encryption 1.1 (AES-GCM + RSA-OAEP-SHA256, plus detached binary AEAD / `CipherReference`), and optional pre-dispatch CoreWCF middleware for IHE XUA SAML 2.0 (Bearer, Holder-of-Key, Sender-Vouches), WS-Security 1.1.1, WS-Trust 1.3/1.4 (`WsTrustSerializer`), and SwA/MTOM attachments. | Optional packages | [CRYPTOGRAPHY.md](CRYPTOGRAPHY.md) |
| XPath 1.0 (`System.Text.Xml.XPath`) | Bounded, NativeAOT-compatible W3C XPath 1.0 evaluator over `System.Text.Xml.Dom.XmlDocument` (`XmlXPathExpression`, `XmlXPathDocument`, `XmlXPathContext`, custom variables/functions, `XmlXPathExecutionBudget`). | Optional package | [System.Text.Xml.XPath](../src/System.Text.Xml.XPath/README.md) |
| W3C XSD 1.0 validation (`System.Text.Xml.Schema`) | Streaming, bounded-memory, NativeAOT-compatible W3C XSD 1.0 schema compiler and validator over `Utf8XmlReader` (`XmlSchemaSet`, `XmlCompiledSchema`, O(1) counting content models, facets, identity constraints, sync/async validation; XSD 1.0 only, XSD 1.1 `#965` remains deferred), alongside `XmlSchemaProjection.Export` in core. | Optional package | [System.Text.Xml.Schema](../src/System.Text.Xml.Schema/README.md) |
| ISO Schematron (`System.Text.Xml.Schematron`) | In-process, bounded, NativeAOT-compatible ISO Schematron compiler and validator over `XmlDocument` and `System.Text.Xml.XPath` (`SchematronSchema`, zero XSLT or dynamic codegen). | Optional package | [System.Text.Xml.Schematron](../src/System.Text.Xml.Schematron/README.md) |
| XPath 2.0 & opt-in 3.1 subset (`System.Text.Xml.XPath2`) | Bounded, `IsAotCompatible` W3C XPath 2.0 evaluator with opt-in XPath 3.1 subset (`let`, `!`, `\|\|`, `=>`), typed XDM sequences and exact `xs:decimal` arithmetic, linear-time `NonBacktracking` regex (`matches`/`replace`/`tokenize`), fail-closed `doc()`/`doc-available()`/`document()`, and ISO Schematron `xpath2`/`xpath3` query binding (`UseXPath2()`, `XPath2SchematronQueryBinding`; `xslt2`/`xslt3` fail closed) over `System.Text.Xml.Dom.XmlDocument`. | Optional package | [System.Text.Xml.XPath2](../src/System.Text.Xml.XPath2/README.md) |
| RELAX NG & NVDL (`System.Text.Xml.RelaxNg`) | Streaming, bounded-memory, `IsAotCompatible` ISO/IEC 19757-2 RELAX NG (`.rng` XML and `.rnc` compact syntax) compiler and validator over `Utf8XmlReader` with fail-closed `CatalogRelaxNgResourceResolver` (zero ambient I/O), opt-in `a:defaultValue` annotations, and ISO/IEC 19757-4 NVDL multi-namespace dispatcher (buffered within `MaxDocumentBytes` via `XmlDocument`) across RELAX NG, XSD 1.0, and Schematron. | Optional package | [System.Text.Xml.RelaxNg](../src/System.Text.Xml.RelaxNg/README.md) |
| Opt-in DTD Infoset adapter (`System.Text.Xml.DtdInfoset`) | Opt-in, catalog-jailed, `IsAotCompatible` DTD Infoset adapter (`DtdInfosetReader`, `DtdInfosetDocument`, `CatalogJailedDtdResolver`, `DtdNamedEntityTable`) over core `System.Text.Xml` and `System.Text.Xml.Catalogs`; core `AllowDtd = false` default remains untouched. | Optional package | [System.Text.Xml.DtdInfoset](../src/System.Text.Xml.DtdInfoset/README.md) |
| `DataContractSerializer` parity | `DataContractXmlTypeInfoResolver` supporting `[DataContract]`, `[DataMember]`, `[CollectionDataContract]`, `[IgnoreDataMember]`, `[KnownType]`, `[EnumMember]`, `EmitDefaultValue`, `Order`, and `IsReference` (`XmlReferenceHandler.PreserveDataContract` / `PreserveDataContractIsReference`). | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#contracts-and-mapping), [BCL-PARITY-TRIAGE.md](BCL-PARITY-TRIAGE.md) |
| Streaming MTOM / XOP | `XmlMtomSerializer`, `XmlMtomPackageWriter`, `XmlMtomPackageReader`, streaming `XmlMultipartReader`, and `XmlXopLimits` for streaming MIME `multipart/related` (`application/xop+xml`) packages with bounded spill-to-disk attachments and AOT-safe `XmlSerializerContext` overloads. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#reading-and-writing) |
| `xml:id`, `xml:base` & XInclude 1.0/1.1 | `XmlId` / `XmlDocument.ValidateXmlIds`, `XmlBaseScope` / `XmlBaseUri`, and opt-in bounded XInclude 1.0/1.1 processing (`XmlIncludeProcessor`, `XmlIncludeOptions`, `IXmlIncludeResolver`). | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#engines-and-editions) |
| IHE cross-gateway query fixtures | ITI-38 LeafClass, ObjectRef routing, consolidated PartialSuccess, errors and missing home through synthetic contracts. | Test coverage | [Scope and wire cases](../tests/System.Text.Xml.CoreWCF.Tests/Fixtures/Iti38/) |
| Fuzzing & BCL parity suites | 7-target SharpFuzz / in-process mutation fuzzing harness (`tools/System.Text.Xml.Fuzzing`), permanent fuzz regression suite (`tests/System.Text.Xml.FuzzRegressions`), and differential BCL `System.Private.Xml` edge-case parity suite (`tests/System.Text.Xml.BclParity.Tests`). | Test coverage | [FUZZING-AND-SECURITY-AUDIT.md](FUZZING-AND-SECURITY-AUDIT.md), [BCL-PARITY-TRIAGE.md](BCL-PARITY-TRIAGE.md) |
| `JsonDocument` / `JsonNode` & `[JsonExtensionData]` | [Read-only UTF-8 documents](#read-only-utf-8-documents) (`XmlDocument` / `XmlElementView`), [editable XML nodes](#editable-xml-nodes-systemtextxmlnodes) (`XmlElementNode`, `XmlDocumentNode`, `XmlDeclarationNode`, `XmlNamespace`, `DeepEquals`, `XmlElementNodeExtensions`), streaming open wildcards (`[XmlAnyElement]` with optional `(name, namespace)` filters and `[XmlAnyAttribute]`), and `[XmlExtensionData]` for dictionary, `XElement`, and element-list contracts. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#capture-unknown-elements-and-attributes) |
| Polymorphism & reference preservation | Root and nested-property/collection/dictionary allowlisted polymorphism (`WithDerivedTypes`, `[XmlPolymorphic]`, `[XmlDerivedType]`, `[XmlInclude]`, open generic derived-type binding with constraint checks, opt-in C# 15 `closed` hierarchy inference via `InferClosedTypePolymorphism`, `{urn:system-text-xml:polymorphism:v1}type`, `UseXsiTypeDiscriminator`, and custom `TypeDiscriminatorAttribute` across reflection, source generation, and NativeAOT) plus object identity preservation (`XmlReferenceHandler.Preserve`, `PreserveDataContract`, `PreserveDataContractIsReference`, and `IgnoreCycles`). | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#derived-types-and-cycles) |
| Native AOT and trimming | Package consumers and published smoke programs exercise a finite set of contracts on .NET 10 and 11. Reflection paths can still require dynamic code or preserved members. | Tested scenarios | [Smoke program](../tests/System.Text.Xml.PublishSmoke/), [Engineering checks](ENGINEERING.md) |
| Additional encodings, external DTD, XML 1.1, C14N 1.1 | Built-in UTF-8 and UTF-16, optional legacy encodings (`ISO-8859-1`, `Windows-1252`, `US-ASCII`), opt-in `AllowAdditionalEncodings` + `EncodingProvider`, opt-in bounded `ExternalDtdResolver` + `XmlExternalDtdLimits`, XML 1.1 / Namespaces 1.1 (`XmlVersion.Xml11` across `CoreXmlReader`, `Utf8XmlReader`, `Utf8XmlWriter`, `XmlDocument`, and `XmlSerializer`), and Inclusive C14N 1.1 (with and without comments) in `System.Text.Xml.Cryptography`. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md#engines-and-editions), [CRYPTOGRAPHY.md](CRYPTOGRAPHY.md) |
| C# 15 unions & F# discriminated unions | XML union contract (`[XmlUnion]`, `XmlUnionRepresentation.Tagged` / `DiscriminatorAttribute` / `Unwrapped`, `XmlUnionCaseInfo`, 4-tier `XmlUnionTypeClassifier` / `XmlUnionTypeClassifierFactory` + `XmlUnionStructuralClassifier`, AOT-safe `XmlTypeInfo.CreateUnion<T>`). C# 15 `union` & custom boxing-free `[Union]` reflection + Roslyn source generation (`STXG006` ambiguity diagnostic) with selected Trimmed/NativeAOT smoke cases on `net11.0`; reflection-only F# discriminated union support (class & `[<Struct>]`, zero compile-time `FSharp.Core` dependency) on `net10.0` & `net11.0`. | Implemented | [ENGINEERING.md](ENGINEERING.md) |
| `.NET 11` / `C# 15` platform evolution | Multi-targeted `net10.0;net11.0` with `.NET 11` Runtime Async V2, zero-`#if` file-suffixed multi-targeting layout, `.NET 11` memory-backed streams/sequences, C# 15 unions & F# discriminated unions, closed hierarchy polymorphism + open generic derived types, strongly typed metadata + `[UnsafeAccessor]` generated contracts, expanded XML naming, type-level ignore, open generic `[XmlConverter]`, `.NET 11` `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128` codecs & dictionary keys, `IReadOnlySet<T>`, and `[XmlExtensionData]`, and async sequence serialization (`SerializeAsyncEnumerable` + nested `IAsyncEnumerable<T>`) + reusable `XmlWriterOptions` / `Utf8XmlWriter.Reset` / `Utf8XmlStreamWriter.Reset` implemented. [Reader conversions](ENGINEERING.md#reader-conversions-and-platform-audit) uses the .NET 11 span-based Base64 decoder for typed XML reader content. | [Platform review](ENGINEERING.md#servicing-and-contract-review) | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |


## Read-only UTF-8 documents

Use `System.Text.Xml.Dom` to inspect a complete UTF-8 document without mapping it to a class.
The separate namespace avoids ambiguity for callers that also use `System.Xml.XmlDocument`.

```csharp
using System.Text.Xml.Dom;

using var document = XmlDocument.Parse("<order xmlns='urn:shop'><item id='7'>A &amp; B</item></order>"u8);
foreach (XmlElementView item in document.RootElement.EnumerateElements())
{
    if (item.LocalName == "item" && item.NamespaceUri == "urn:shop")
        Console.WriteLine($"{item.GetAttribute("id")}: {item.GetInnerText()}"); // 7: A & B
}
```

The document owns a pooled copy of the UTF-8 input and an unmanaged flat index. Dispose it after
using all views. `XmlDocument.Parse` accepts `ReadOnlySpan<byte>`, `ReadOnlyMemory<byte>`,
`ReadOnlySequence<byte>`, `string`, and `Stream`, and `XmlDocument.ParseAsync` accepts `Stream`
and `PipeReader` without closing or completing the caller's transport. The default limit is 16 MiB
of input, not a cap on total managed memory; exceeding depth, attribute, name-length, or document-byte
quotas throws typed `XmlProcessingException` with `XmlProcessingFailureKind`. `Utf8XmlReaderOptions` controls the XML version
(`XmlVersion.Xml10` or `XmlVersion.Xml11`), XML 1.0 edition, and structural limits;
`XmlDocument.Parse` supports XML 1.1 documents when `Utf8XmlReaderOptions.Version = XmlVersion.Xml11`,
while non-UTF-8 encoding declarations and DTD processing remain rejected on the UTF-8 DOM. Attribute
lookup uses local name and namespace URI; an unprefixed attribute has no namespace even under a
default namespace.

`XmlElementView` exposes zero-allocation struct enumerators for direct child elements
(`EnumerateElements`, with optional expanded-name filter), non-declaration attributes
(`EnumerateAttributes`), and mixed-content child nodes (`EnumerateNodes` yielding `XmlNodeView`
across `Element`, `Text`, `CData`, `Comment`, `ProcessingInstruction`, and `Whitespace`), plus
non-allocating `LocalNameEquals`/`NamespaceUriEquals` comparisons, `Parent`/`TryGetElement`/
`TryGetAttribute`/`GetXmlId` helpers, `XmlElementView.DeepEquals`, and direct `Deserialize<T>`
binding helpers. Use `RawUtf8Length` and `TryCopyRawUtf8` for the original bytes,
including skipped events. A raw child slice can depend on ancestor bindings. To replay or convert a
subtree with inherited namespace bindings, use `WriteTo(Utf8XmlWriter)` (with `NamespaceMode` and
`LexicalMode` enabled when needed), `WriteTo(CoreXmlWriter)`, or `ToElementNode()`. Replay includes
inherited bindings but not skipped events; it preserves content, not quote style, entity spelling,
or the surrounding declaration and prolog.

## Editable XML nodes (`System.Text.Xml.Nodes`)

`XmlElementNode` represents an owned, mutable XML element subtree with ordered mixed content
(`XmlElementNode`, `XmlTextNode`, `XmlCDataNode`, `XmlCommentNode`, `XmlProcessingInstructionNode`)
and standalone immutable attributes (`XmlAttributeNode`). `System.Xml.Linq`-style helpers include
`XmlDocumentNode` (with optional `XmlDeclarationNode` and prolog/epilog nodes), `XmlNamespace`
(`ns + "local"` -> `XmlExpandedName`), structural equality (`XmlNode.DeepEquals`,
`XmlDocumentNode.DeepEquals`), `XmlElementNode.Deserialize<T>` / `XmlDocumentNode.Deserialize<T>`,
and chained sequence extension methods on `XmlElementNodeExtensions` (`Elements`, `Descendants`,
`DescendantsAndSelf`, `Ancestors`, etc.). `XmlElementNode` works both as a mapped serializer
member (buffered and streaming), for open wildcard capture (`[XmlAnyElement]` with optional
`(name, namespace)` filters and `[XmlAnyAttribute]`, streaming incrementally without full-document
buffering), and standalone via `XmlElementNode.Parse(...)`, `XmlSerializer.SerializeToNode<T>(...)`,
`XmlElementView.ToElementNode()`, `WriteTo(CoreXmlWriter)`, `WriteTo(Utf8XmlWriter)`, and
`ToXmlString()`.

## SOAP and healthcare examples

These synthetic messages illustrate specific contracts and failure modes.
Check the endpoint's binding, quotas, schema and trust policy before use.

- SOAP headers, faults and WSDL: [generated clients](../tools/WsdlInterop/README.md)
- XUA claims and [signature verification in a test host](../tools/XuaVerification/README.md)
- ITI-55 discovery and deferred callbacks
- XCA and XCDR metadata and [document streaming limits](../tools/DocumentStreaming/BUDGET.md)
- [C-CDA checks](../tools/CcdaValidation/README.md), [MHD retrieval](../tools/MhdRetrieval/README.md), and FHIR directory validation
