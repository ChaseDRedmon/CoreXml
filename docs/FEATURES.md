# `System.Text.Json` → `System.Text.Xml` Feature Map

This document maps `System.Text.Json` capability areas to their current status in `System.Text.Xml`.
GitHub issues and milestones are the authoritative task tracker; measured performance and conformance evidence live in [PERFORMANCE.md](PERFORMANCE.md) and [CONFORMANCE.md](CONFORMANCE.md).

## Architecture Overview

The synchronous serializer supports reflection and generated contracts. The
async APIs accept streams and pipes. The [CoreWCF adapter](../src/System.Text.Xml.CoreWCF/README.md)
works with the framework's dictionary readers and writers. Select the appropriate
contract and [check the supported shapes](FEATURE-GUIDE.md) before changing a service.

## Capability Matrix

| `System.Text.Json` Area | `System.Text.Xml` Equivalent & Current Support | Status | References / Tracking |
| --- | --- | --- | --- |
| Core `Serialize` / `Deserialize` (generic & runtime `Type`) | `XmlSerializer` across `string`, `ReadOnlySpan<char>`, `byte[]`, `ReadOnlySpan<byte>`, `Stream`, `PipeReader`, `PipeWriter`, `CoreXmlReader`, and `CoreXmlWriter` (plus `XmlSerializerContext.TrySerialize` to `IBufferWriter<byte>`), with `XmlSerializerOptions`, `XmlSerializerContext`, and `XmlTypeInfo<T>` overloads. | Implemented | [GETTING-STARTED.md](GETTING-STARTED.md), [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| UTF-8 token APIs (`Utf8JsonReader` / `Utf8JsonWriter`) | `Utf8XmlReader` (`ref struct` multi-segment SIMD pull reader with `Utf8XmlReaderState`), `Utf8XmlWriter` (`IBufferWriter<byte>` + `XmlEncodedText` pre-encoded UTF-8 literals), and `Utf8XmlStreamWriter`. | Token APIs | [UTF8-TOKENS.md](UTF8-TOKENS.md) |
| Incremental async streaming & `IAsyncEnumerable<T>` | `SerializeAsyncEnumerable` writes a wrapped List document or record-separated XML documents to a stream or pipe. Async object writers support nested async sequences. Pull enumeration reads built-in scalar items from a single List document. Complex-item sequence input and nested async sequence input remain unsupported. | Implemented (subset) | [#137](https://github.com/ChaseDRedmon/System.Text.Xml/issues/137), [platform guide](ENGINEERING.md#servicing-and-contract-review) |
| Roslyn Source Generation (`[JsonSerializable]`) | `[XmlSerializable]`, `[XmlSourceGenerationOptions]`, `XmlSerializerContext` (`Context.Default`, frozen `Options`, typed `XmlTypeInfo<T>`, `TrySerialize`/`TryDeserialize` UTF-8 + `CoreXmlWriter`/`CoreXmlReader` fast paths, `[UnsafeAccessor]` inaccessible members/constructors, byref `in`/`ref`/`ref readonly`/`out` ctor parameters, opt-in `PreserveInitOnlyPropertyDefaults`, C# 15 union & closed-hierarchy/open-generic polymorphic source generation, `STXG001`–`STXG009` diagnostics). | Implemented | [GETTING-STARTED.md](GETTING-STARTED.md), [#515](https://github.com/ChaseDRedmon/System.Text.Xml/issues/515), [#133](https://github.com/ChaseDRedmon/System.Text.Xml/issues/133), [#134](https://github.com/ChaseDRedmon/System.Text.Xml/issues/134), [#135](https://github.com/ChaseDRedmon/System.Text.Xml/issues/135) |
| XML 1.0 Fourth and Fifth Edition profiles | Selectable `Xml10Edition.Fourth` / `Xml10Edition.Fifth`, secure defaults (`AllowDtd = false`, external DTD/entity refusal), `MaxDepth`, `MaxCharactersInDocument`, `MaxCharactersFromEntities`, strict UTF-8/UTF-16/surrogate validation. | Tested subsets | [CONFORMANCE.md](CONFORMANCE.md), [XML-EDITION-PROFILES.md](XML-EDITION-PROFILES.md), [DTD-VALIDATION-CONTROLS.md](DTD-VALIDATION-CONTROLS.md) |
| Contract attributes & XML shapes | `[XmlRoot]`, `[XmlElement]` (including `IsUnwrapped = true` repeated sibling collections), `[XmlAttribute]`, `[XmlText]` (including zero-copy `byte[]` Base64), `[XmlArrayItem]`, `[XmlIgnore]` (with `XmlIgnoreCondition`), `[XmlPropertyOrder]`, `[XmlRequired]`, `[XmlIncludeMember]`, `[XmlConstructor]`, `[XmlUnmappedMemberHandling]`. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md), [#135](https://github.com/ChaseDRedmon/System.Text.Xml/issues/135) |
| Formatting (`WriteIndented`, indent/newline controls) | `WriteIndented`, `IndentCharacter` (space/tab), `IndentSize` (`0`–`127`), `NewLine` (`LF`/`CRLF`) across runtime and generated defaults, preserving `xml:space="preserve"`, text/scalar/nil, and custom converter content. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Options, caching & metadata resolvers | Frozen `XmlSerializerOptions`, shared `XmlSerializerOptions.Default`, mutable copy constructor, `MakeReadOnly(bool)`, `GetTypeInfo`/`TryGetTypeInfo` (non-generic and strongly typed `GetTypeInfo<T>()`/`TryGetTypeInfo<T>`), `XmlTypeInfoResolver.Combine`, `WithAddedModifier`, and `EnableReflectionContractDiscovery` feature switch. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md), [#135](https://github.com/ChaseDRedmon/System.Text.Xml/issues/135) |
| Naming policies & case sensitivity | `PropertyNameCaseInsensitive` (local member names), `XmlNamingPolicy` + built-in `CamelCase`, `PascalCase`, `SnakeCaseLower`/`Upper`, `KebabCaseLower`/`Upper`, `DictionaryKeyPolicy`, member and type policies, and `XmlKnownNamingPolicy` for generated defaults. | Implemented (subset) | [#136](https://github.com/ChaseDRedmon/System.Text.Xml/issues/136) |
| Null, default & directional ignore conditions | `xsi:nil`, `IgnoreNullValues`, `DefaultIgnoreCondition` (`Never`, `WhenWritingDefault`, `WhenWritingNull`), per-property `XmlIgnoreCondition` (`Always`, `WhenWriting`, `WhenReading`), and `XmlPropertyInfo.ShouldSerialize` predicates. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Constructors, `init`, `required`, & NRT annotations | Parameterless + automatic lone-public-constructor + `[XmlConstructor]` (public and attributed inaccessible) + `in`/`ref`/`ref readonly`/`out` parameters, optional parameter defaults, `init`-only and C# `required` properties (with `SetsRequiredMembers`, source-backed hierarchies, and opt-in `PreserveInitOnlyPropertyDefaults` seed preservation), `RespectRequiredConstructorParameters`, and `RespectNullableAnnotations`. | Implemented (subset) | [#6](https://github.com/ChaseDRedmon/System.Text.Xml/issues/6), [#135](https://github.com/ChaseDRedmon/System.Text.Xml/issues/135) |
| Primitives & BCL scalars | Owned invariant XML lexical conversions for primitives, `decimal`, `Half`, `Int128`/`UInt128`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `Guid`, `Version`, enums, and SIMD UTF-8 Base64 for `byte[]`/`Memory<byte>`/`ReadOnlyMemory<byte>`. Opt in to [hexadecimal and see the scalar profile](evidence/p15/scalars/README.md) with `XmlHexBinary`. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Collections & immutable collections | `T[]`, `List<T>`, `IList<T>`/`ICollection<T>`/`IEnumerable<T>`/`IReadOnlyList<T>`/`IReadOnlyCollection<T>`, `Collection<T>`, `ObservableCollection<T>`, `HashSet<T>`/`ISet<T>`/`SortedSet<T>`, `Queue<T>`, `Stack<T>`, `LinkedList<T>`, `ConcurrentQueue<T>`, `ConcurrentStack<T>`, `ImmutableArray<T>`, `ImmutableList<T>`, `ImmutableHashSet<T>`, `ImmutableSortedSet<T>`, `ImmutableQueue<T>`, `ImmutableStack<T>`, and `IImmutable*` interfaces. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Dictionaries | String-keyed `Dictionary<string, T>`, `IDictionary<string, T>`, `IReadOnlyDictionary<string, T>`, `SortedDictionary<string, T>`, `SortedList<string, T>`, `ConcurrentDictionary<string, T>`, `ImmutableDictionary<string, T>`, `ImmutableSortedDictionary<string, T>`, and `IImmutableDictionary<string, T>` with `<Entry key="...">` representation and `DictionaryKeyPolicy`. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| Custom converters & callbacks | `XmlConverter<T>`, `XmlConverterFactory` (cached per frozen options/type), and `IXmlOnSerializing` / `IXmlOnSerialized` / `IXmlOnDeserializing` / `IXmlOnDeserialized` lifecycle interfaces. | Implemented | [FEATURE-GUIDE.md](FEATURE-GUIDE.md) |
| HTTP, ASP.NET Core & CoreWCF integrations | `System.Net.Http.Xml` (`XmlContent`, `HttpClientXmlExtensions`, `HttpContentXmlExtensions`), `System.Text.Xml.AspNetCore` (`PipeReader`/`PipeWriter` MVC formatters), and `System.Text.Xml.CoreWCF` (`[UseSystemTextXml]` SOAP 1.1/1.2 with direct pooled `XmlDictionary*` bridge). | Implemented (preview) | [System.Net.Http.Xml](../src/System.Net.Http.Xml/README.md), [System.Text.Xml.AspNetCore](../src/System.Text.Xml.AspNetCore/README.md), [System.Text.Xml.CoreWCF](../src/System.Text.Xml.CoreWCF/README.md) |
| Zstandard transport | Compress pipes and reuse immutable entry frames on .NET 11. | Optional package | [System.Text.Xml.Compression](../src/System.Text.Xml.Compression/README.md) |
| XML and JSON | Convert bounded inputs with an explicit contract or conventions. The ASP.NET Core bridge handles FHIR R4 directory messages. | Optional packages | [Converter](../src/System.Text.Xml.Json/README.md), [HTTP bridge](../src/System.Text.Xml.Json.AspNetCore/README.md) |
| XML Cryptography & SOAP Message Security | Streaming UTF-8 Exc-C14N / C14N 1.0, bounded preflight, XMLDSig 1.1 (enveloped, enveloping, detached, multi-reference), XML Encryption 1.1 (AES-GCM + RSA-OAEP-SHA256), plus optional pre-dispatch CoreWCF middleware for IHE XUA SAML 2.0, WS-Security 1.1.1, and SwA/MTOM attachments. | Optional packages | [CRYPTOGRAPHY.md](CRYPTOGRAPHY.md), [Qualification Report](evidence/p16/qualification-691.md) |
| IHE cross-gateway query fixtures | ITI-38 LeafClass, ObjectRef routing, consolidated PartialSuccess, errors and missing home through synthetic contracts. | Test coverage | [Scope and wire cases](../tests/System.Text.Xml.CoreWCF.Tests/Fixtures/Iti38/) |
| `JsonDocument` / `JsonNode` & `[JsonExtensionData]` | `[XmlExtensionData]` captures unknown content in selected dictionary, `XElement` and element-list contracts. [Read-only UTF-8 documents](#read-only-utf-8-documents) support mixed content. Mutable nodes and wildcard member attributes remain separate work. | Implemented (subset) | [#136](https://github.com/ChaseDRedmon/System.Text.Xml/issues/136), [#519](https://github.com/ChaseDRedmon/System.Text.Xml/issues/519), [#571](https://github.com/ChaseDRedmon/System.Text.Xml/issues/571) |
| Polymorphism & reference preservation | Root-level allowlisted polymorphism (`WithDerivedTypes`, `[XmlPolymorphic]`, `[XmlDerivedType]`, `[XmlInclude]`, open generic derived-type binding with constraint checks, opt-in C# 15 `closed` hierarchy inference via `InferClosedTypePolymorphism`, `{urn:system-text-xml:polymorphism:v1}type` and `xsi:type` discriminators across reflection, source generation, and NativeAOT) plus `IgnoreReferenceCycles`; nested-property polymorphism and `ReferenceHandler.Preserve` remain tracked separately. | Partial | [#134](https://github.com/ChaseDRedmon/System.Text.Xml/issues/134), [#520](https://github.com/ChaseDRedmon/System.Text.Xml/issues/520) |
| Native AOT and trimming | Package consumers and published smoke programs exercise a finite set of contracts on .NET 10 and 11. Reflection paths can still require dynamic code or preserved members. | Tested scenarios | [Smoke program](../tests/System.Text.Xml.PublishSmoke/), [Engineering checks](ENGINEERING.md) |
| Additional encodings, external DTD, XML 1.1, Exc-C14N | UTF-8 and UTF-16 are built in. The [core byte reader](XML-EDITION-PROFILES.md#async-byte-admission) offers optional ISO-8859-1 and Windows-1252. [HTTP charset selection](../src/System.Net.Http.Xml/README.md#encoded-input-and-output) also supports strict US-ASCII. Additional `EncodingProvider` encodings, opt-in external DTD resources, XML 1.1 / Namespaces 1.1, and extended C14N profiles are tracked as separate backlog items. | Partial | [#250](https://github.com/ChaseDRedmon/System.Text.Xml/issues/250), [#259](https://github.com/ChaseDRedmon/System.Text.Xml/issues/259), [#304](https://github.com/ChaseDRedmon/System.Text.Xml/issues/304), [#305](https://github.com/ChaseDRedmon/System.Text.Xml/issues/305) |
| C# 15 unions & F# discriminated unions | XML union contract (`[XmlUnion]`, `XmlUnionRepresentation.Tagged` / `DiscriminatorAttribute` / `Unwrapped`, `XmlUnionCaseInfo`, 4-tier `XmlUnionTypeClassifier` / `XmlUnionTypeClassifierFactory` + `XmlUnionStructuralClassifier`, AOT-safe `XmlTypeInfo.CreateUnion<T>`). C# 15 `union` & custom boxing-free `[Union]` reflection + Roslyn source generation (`STXG006` ambiguity diagnostic) with selected Trimmed/NativeAOT smoke cases on `net11.0`; reflection-only F# discriminated union support (class & `[<Struct>]`, zero compile-time `FSharp.Core` dependency) on `net10.0` & `net11.0`. | Implemented | [#133](https://github.com/ChaseDRedmon/System.Text.Xml/issues/133), [ENGINEERING.md](ENGINEERING.md) |
| `.NET 11` / `C# 15` platform evolution | Multi-targeted `net10.0;net11.0` with `.NET 11` Runtime Async V2 (`#130`), zero-`#if` file-suffixed multi-targeting layout (`#540`), `.NET 11` memory-backed streams/sequences (`#132`), C# 15 unions & F# discriminated unions (`#133`), closed hierarchy polymorphism + open generic derived types (`#134`), strongly typed metadata + `[UnsafeAccessor]` generated contracts (`#135`), expanded XML naming, type-level ignore, open generic `[XmlConverter]`, `.NET 11` `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128` codecs & dictionary keys, `IReadOnlySet<T>`, and `[XmlExtensionData]` (`#136`), and async sequence serialization (`SerializeAsyncEnumerable` + nested `IAsyncEnumerable<T>`) + reusable `XmlWriterOptions` / `Utf8XmlWriter.Reset` / `Utf8XmlStreamWriter.Reset` (`#137`) implemented. [P7H](ENGINEERING.md#p7h-reader-conversions-and-platform-audit) uses the .NET 11 span-based Base64 decoder for typed XML reader content. | [Platform review](ENGINEERING.md#servicing-and-contract-review) | [#131](https://github.com/ChaseDRedmon/System.Text.Xml/issues/131) (`#130`, `#132`–`#137`, `#540`, `#138`) |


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
of input, not a cap on total managed memory. `Utf8XmlReaderOptions` controls the XML 1.0 edition
and the reader's structural limits; XML 1.1 declarations, non-UTF-8 encoding declarations, and DTD
processing are rejected. Attribute lookup uses local name and namespace URI; an unprefixed
attribute has no namespace even under a default namespace.

`XmlElementView` exposes zero-allocation struct enumerators for direct child elements
(`EnumerateElements`, with optional expanded-name filter), non-declaration attributes
(`EnumerateAttributes`), and mixed-content child nodes (`EnumerateNodes` yielding `XmlNodeView`
across `Element`, `Text`, `CData`, `Comment`, `ProcessingInstruction`, and `Whitespace`), plus
non-allocating `LocalNameEquals`/`NamespaceUriEquals` comparisons and `Parent`/`TryGetElement`/
`TryGetAttribute` helpers. Use `RawUtf8Length` and `TryCopyRawUtf8` for the original bytes,
including skipped events. A raw child slice can depend on ancestor bindings. To replay or convert a
subtree with inherited namespace bindings, use `WriteTo(Utf8XmlWriter)` (with `NamespaceMode` and
`LexicalMode` enabled when needed), `WriteTo(CoreXmlWriter)`, or `ToElementNode()`. Replay includes
inherited bindings but not skipped events; it preserves content, not quote style, entity spelling,
or the surrounding declaration and prolog.

## Editable XML nodes (`System.Text.Xml.Nodes`)

`XmlElementNode` represents an owned, mutable XML element subtree with ordered mixed content
(`XmlElementNode`, `XmlTextNode`, `XmlCDataNode`, `XmlCommentNode`, `XmlProcessingInstructionNode`)
and standalone immutable attributes (`XmlAttributeNode`). It works both as a mapped serializer
member (buffered and streaming), for open wildcard capture (`[XmlAnyElement]` with optional
`(name, namespace)` filters and `[XmlAnyAttribute]`, streaming incrementally without full-document
buffering), and standalone via `XmlElementNode.Parse(...)`, `XmlElementView.ToElementNode()`,
`WriteTo(CoreXmlWriter)`, `WriteTo(Utf8XmlWriter)`, and `ToXmlString()`.

## SOAP and healthcare examples

These synthetic messages illustrate specific contracts and failure modes.
Check the endpoint's binding, quotas, schema and trust policy before use.

- [SOAP headers, faults and WSDL](evidence/p15/interop/README.md) and [generated clients](../tools/WsdlInterop/README.md)
- [XUA claims](evidence/p15/xua/README.md) and [signature verification in a test host](../tools/XuaVerification/README.md)
- [ITI-55 discovery](evidence/p15/xcpd/README.md) and [deferred callbacks](evidence/p14/deferred/README.md)
- [XCA and XCDR metadata](evidence/p15/metadata/README.md) and [document streaming limits](../tools/DocumentStreaming/BUDGET.md)
- [C-CDA checks](../tools/CcdaValidation/README.md), [MHD retrieval](../tools/MhdRetrieval/README.md) and [FHIR directory validation](evidence/p15/directory/README.md)
