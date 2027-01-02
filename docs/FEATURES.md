# CoreXml Feature Map & Guide

This document maps `System.Text.Json` / `System.Xml` capability areas to their current status in `CoreXml` and summarizes the shipping contracts, I/O shapes, UTF-8 token APIs, and documented bounds. Measured performance lives in [BENCHMARKS.md](BENCHMARKS.md), conformance and intentional `System.Xml` divergences live in [CONFORMANCE.md](CONFORMANCE.md), and the full package list lives in [PACKAGES.md](PACKAGES.md). Authoritative per-issue status lives in [GitHub issues](https://github.com/ChaseDRedmon/CoreXml/issues).

> **Status:** pre-1.0 (`0.5.0` pre-release), independent library. "Implemented" below means code exists and is test-verified within the documented profile — not complete `System.Text.Json` or legacy `System.Xml` parity, certification, or general AOT safety.

## Architecture Overview

The synchronous serializer supports reflection and Roslyn source-generated contracts on `CoreXml`'s owned XML engines (zero `System.Xml` / `SignedXml` runtime delegations), routed via an O(1) `XmlInputRouteClassifier` and precomputed `XmlSerializerOptions` fast-path capability bitmask directly onto Tier-1 UTF-8 fast paths (including XML 1.0 declaration prologs, value-type `struct`/`record struct` DTOs, polymorphic/`closed`/choice/union hierarchies, inline dictionaries, `XmlElementNode` & pure concrete cyclic graphs, and bounded non-`MemoryStream` single-flush writes). Async APIs accept `Stream` and `PipeReader`/`PipeWriter`. The [CoreWCF adapter](../src/CoreXml.CoreWCF/README.md) bridges directly to CoreWCF dictionary readers and writers.

## Capability Matrix

| `System.Text.Json` Area | `CoreXml` Equivalent & Current Support | Status | References |
| --- | --- | --- | --- |
| Core `Serialize` / `Deserialize` (generic & runtime `Type`) | `XmlSerializer` across `string`, `ReadOnlySpan<char>`, `byte[]`, `ReadOnlySpan<byte>`, `IBufferWriter<byte>`, `Stream`, `PipeReader`, `PipeWriter`, `CoreXmlReader`, and `CoreXmlWriter` (plus `XmlRootOverride`, `SerializeToNode<T>` / `XmlElementNode.Deserialize<T>` / `XmlElementView.Deserialize<T>`, and opt-in `IXmlSerializable` via `XmlSerializableConverterFactory`), with `XmlSerializerOptions`, `XmlSerializerContext`, and `XmlTypeInfo<T>` overloads. | Implemented | [GETTING-STARTED.md](GETTING-STARTED.md), [Reading & Writing](#reading-and-writing) |
| UTF-8 token APIs (`Utf8JsonReader` / `Utf8JsonWriter`) | `Utf8XmlReader` (`ref struct` multi-segment SIMD pull reader with `Utf8XmlReaderOptions`, `Utf8XmlReaderState`, `MaxNamespaceDeclarations`, `FragmentMode`, `{LocalName,Name,Prefix}ByteLength`, `TryCopy*To`, `UnescapeToString`, XML 1.0 4e/5e & XML 1.1), `Utf8XmlStartTag`, `Utf8XmlNamespaceResolver` (inherited-declaration writers), `Utf8XmlWriter` (`IBufferWriter<byte>`, `XmlWriterOptions`, `Reset(...)`, `AddInheritedNamespace*`, `WriteAttributeFragment`, validated `WriteRawUtf8`, `XmlEncodedText`), `Utf8XmlStreamWriter`, `Utf8XmlStreamBuffer` (`MaxTotalBytes`/`IsTotalBytesLimitReached`), `XmlPooledBufferWriter` (`MaxBytes`/`MaxBytesExceeded`, `TryReadFrom*`), `XmlStreamBufferWriter` (`Abort`/`IsAborted`), and `XmlPrefixedReadStream`. | Implemented | [UTF-8 Token & Buffer APIs](#utf-8-token-and-buffer-apis) |
| Incremental async streaming & `IAsyncEnumerable<T>` | `SerializeAsyncEnumerable` and `DeserializeAsyncEnumerable` stream both scalar and complex items over `Stream` and `PipeWriter`/`PipeReader` in `WrappedDocument` and `0x1E` `FramedDocuments` modes, with `XmlSerializerOptions`, `XmlSerializerContext`, `XmlTypeInfo<T>`, `XmlRootOverride`, and `itemName` support, plus nested `IAsyncEnumerable<T>` on both async write and async read. | Implemented | [Async Streaming](#async-streaming-bounded-profile) |
| Roslyn Source Generation (`[JsonSerializable]`) | `[XmlSerializable]`, `[XmlSourceGenerationOptions]`, `XmlSerializerContext` (`Context.Default`, frozen `Options`, typed `XmlTypeInfo<T>`, `TrySerialize`/`TryDeserialize` UTF-8 + `CoreXmlWriter`/`CoreXmlReader` fast paths with per-model `[MethodImpl(NoInlining)]` read frames, full Tier-1 parity for extended/modern scalars, `[Flags]`/wide enums, sets/frozen/immutable collections & nullable items, zero-boxing `struct`/`record struct`/tuples, inline dictionaries, `XmlElementNode` & pure concrete cyclic graphs, leaf converters, polymorphic/C# 15 `closed`/choice/union dispatch, `[UnsafeAccessor]` inaccessible members/constructors, byref `in`/`ref`/`ref readonly`/`out` ctor parameters, opt-in `PreserveInitOnlyPropertyDefaults`, BCL member attribute parity, mixed-content contracts, and `CXMLG001`–`CXMLG012` diagnostics). | Implemented | [GETTING-STARTED.md](GETTING-STARTED.md), [ENGINEERING.md](ENGINEERING.md) |
| Roslyn Analyzers, Code Fixes & `System.Xml` Migration | 147 diagnostics (`CXML1001`–`CXML8203`, `CXML9001`–`CXML9009`), 12 generator diagnostics (`CXMLG001`–`CXMLG012`, including opt-in `CXMLG012` Tier-1 bailout reporting), and 87 automated IDE / `dotnet format` code fixes (`82` `CXML*`, `5` `CXMLG*`) spanning core and companion packages; bundled in `CoreXml.nupkg` plus standalone `CoreXml.Analyzers` package and `.editorconfig` migration presets. | Implemented | [analyzers/README.md](analyzers/README.md), [MIGRATION.md](MIGRATION.md) |
| XML 1.0 (4e/5e) & XML 1.1 profiles | Selectable `Xml10Edition.Fourth` / `Xml10Edition.Fifth` and `XmlVersion.Xml10` / `XmlVersion.Xml11` (Namespaces 1.1), secure defaults (`AllowDtd = false`, external DTD/entity refusal unless opted in via `ExternalDtdResolver` + `XmlExternalDtdLimits`), `AllowAdditionalEncodings`/`EncodingProvider`, `MaxDepth`, `MaxCharactersInDocument`, `MaxCharactersFromEntities`, and strict UTF-8/UTF-16/surrogate validation. | Tested subsets | [CONFORMANCE.md](CONFORMANCE.md), [Engines & Editions](#engines-and-editions) |
| Contract attributes & XML shapes | `[XmlRoot]`, `[XmlElement]` (including `IsUnwrapped = true` repeated sibling collections), `[XmlAttribute]`, `[XmlText]` (including zero-copy `byte[]` Base64), `[XmlArray]`, `[XmlArrayItem]`, `[XmlChoiceIdentifier]`, `[XmlEnum]`, `[XmlNamespaceDeclarations]` (`XmlSerializerNamespaces`), `[DefaultValue]` (`ApplyDefaultValuesOnRead`), `[XmlIgnore]` (with `XmlIgnoreCondition`), `[XmlPropertyOrder]`, `[XmlRequired]`, `[XmlIncludeMember]`, `[XmlConstructor]`, `[XmlUnmappedMemberHandling]`, BCL `System.Xml.Serialization` member attribute parity, `XmlQualifiedName`, and typed ordered mixed-content DTOs (`XmlMixedContentInfo`). | Implemented | [Contracts & Mapping](#contracts-and-mapping), [CONFORMANCE.md](CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences) |
| Formatting (`WriteIndented`, indent/newline controls) | `WriteIndented`, `IndentCharacter` (space/tab), `IndentSize` (`0`–`127`), `NewLine` (`LF`/`CRLF`) across runtime and generated defaults, preserving `xml:space="preserve"`, text/scalar/nil, and custom converter content. | Implemented | [Layout & Formatting](#layout-and-formatting) |
| Options, caching & metadata resolvers | Frozen `XmlSerializerOptions`, shared `XmlSerializerOptions.Default`, mutable copy constructor, `MakeReadOnly(bool)`, `GetTypeInfo`/`TryGetTypeInfo` (non-generic and strongly typed `GetTypeInfo<T>()`/`TryGetTypeInfo<T>`), `XmlTypeInfoResolver.Combine`, `WithAddedModifier`, and `EnableReflectionContractDiscovery` feature switch. | Implemented | [GETTING-STARTED.md](GETTING-STARTED.md#4-options) |
| Naming policies & case sensitivity | `PropertyNameCaseInsensitive` (local member names), `XmlNamingPolicy` + built-in `CamelCase`, `PascalCase`, `SnakeCaseLower`/`Upper`, `KebabCaseLower`/`Upper`, `DictionaryKeyPolicy`, member and type policies, and `XmlKnownNamingPolicy` for generated defaults. | Implemented (subset) | [Contracts & Mapping](#contracts-and-mapping) |
| Null, default & directional ignore conditions | `xsi:nil`, `IgnoreNullValues`, `DefaultIgnoreCondition` (`Never`, `WhenWritingDefault`, `WhenWritingNull`), per-property `XmlIgnoreCondition` (`Always`, `WhenWriting`, `WhenReading`), and `XmlPropertyInfo.ShouldSerialize` predicates. | Implemented | [Nil & Null Semantics](#nil-and-null-semantics) |
| Constructors, `init`, `required`, & NRT annotations | Parameterless + automatic lone-public-constructor + `[XmlConstructor]` (public and attributed inaccessible) + `in`/`ref`/`ref readonly`/`out` parameters, optional parameter defaults, `init`-only and C# `required` properties (with `SetsRequiredMembers`, source-backed hierarchies, and opt-in `PreserveInitOnlyPropertyDefaults` seed preservation), `RespectRequiredConstructorParameters`, and `RespectNullableAnnotations`. | Implemented (subset) | [Constructors & Required Members](#constructors-initialization-and-required-members) |
| Primitives & BCL scalars | Owned invariant XML lexical conversions (`XmlScalar.TryParse{Int64,UInt64,DateTimeOffset,ExactDecimal,XsdDateTime}`, zero `XmlConvert` runtime calls) for primitives, `decimal`, `Half`, `Int128`/`UInt128`, `.NET 11` `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128`, `BigInteger`, `Complex`, `Rune`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`, `TimeZoneInfo`, `CultureInfo`, `Guid`, `Uri`, `Version`, `IPAddress`, `IPNetwork`, `IPEndPoint`, `XmlQualifiedName`, `XmlExpandedName`, enums, `ArraySegment<byte>`, `Memory<byte>`, `ReadOnlyMemory<byte>`, `XmlName.IsValidXmlChars`, `XmlWhitespace.{CharSearchValues,Utf8SearchValues,IsAllXmlWhitespace}`, `XmlEncoding.CountUtf16Chars`, and SIMD UTF-8 Base64 (`XmlHexBinary` for opt-in hex). | Implemented | [Scalars](#scalars) |
| Collections & immutable collections | `T[]`, `List<T>`, `IList<T>`/`ICollection<T>`/`IEnumerable<T>`/`IReadOnlyList<T>`/`IReadOnlyCollection<T>`, `Collection<T>`, `ReadOnlyCollection<T>`, `ObservableCollection<T>`, `HashSet<T>`/`ISet<T>`/`IReadOnlySet<T>`/`SortedSet<T>`/`FrozenSet<T>`, `Queue<T>`, `Stack<T>`, `LinkedList<T>`, `ConcurrentQueue<T>`, `ConcurrentStack<T>`, `ImmutableArray<T>`, `ImmutableList<T>`, `ImmutableHashSet<T>`, `ImmutableSortedSet<T>`, `ImmutableQueue<T>`, `ImmutableStack<T>`, `IImmutable*` interfaces, and nullable reference/value items (`List<int?>`, `Order?[]?`). | Implemented | [Collections & Dictionaries](#collections-and-dictionaries) |
| Dictionaries | String-keyed `Dictionary<string, T>`, `IDictionary<string, T>`, `IReadOnlyDictionary<string, T>`, `FrozenDictionary<string, T>`, `SortedDictionary<string, T>`, `SortedList<string, T>`, `ConcurrentDictionary<string, T>`, `ImmutableDictionary<string, T>`, `ImmutableSortedDictionary<string, T>`, and `IImmutableDictionary<string, T>` with `<Entry key="...">` representation, inline Tier-1 fast paths, and `DictionaryKeyPolicy`. | Implemented | [Collections & Dictionaries](#collections-and-dictionaries) |
| Custom converters & callbacks | `XmlConverter<T>`, `XmlConverterFactory` (cached per frozen options/type), and `IXmlOnSerializing` / `IXmlOnSerialized` / `IXmlOnDeserializing` / `IXmlOnDeserialized` lifecycle interfaces. | Implemented | [Contracts & Mapping](#contracts-and-mapping) |
| HTTP, ASP.NET Core & CoreWCF integrations | `CoreXml.Http` (`XmlContent`, `HttpClientXmlExtensions`, `HttpContentXmlExtensions`), `CoreXml.AspNetCore` (`PipeReader`/`PipeWriter` MVC formatters with zero-cost-when-unobserved `CoreXmlAspNetCoreTelemetry`), and `CoreXml.CoreWCF` (`[UseCoreXml]` SOAP 1.1/1.2 with direct pooled `XmlDictionary*` bridge, `CoreXmlMtomMessageEncodingBindingElement`, `CoreXmlSoapFaultSerializer`, `WsAddressingHeaders`, and zero-cost-when-unobserved `CoreXmlCoreWcfTelemetry`). | Implemented (preview) | [PACKAGES.md](PACKAGES.md) |
| Observability (`Meter` & `ActivitySource`) | Zero-cost-when-unobserved BCL `System.Diagnostics.Metrics.Meter` and `System.Diagnostics.ActivitySource` telemetry with strictly low-cardinality constant tags (zero URL, SOAP action, or PHI leakage): `XmlTelemetry` (`CoreXml` meter: `corexml.quota.rejections`), `CoreXmlAspNetCoreTelemetry` (`CoreXml.AspNetCore` meter/activity: `corexml.aspnetcore.operations`, `corexml.aspnetcore.duration`), `CoreXmlCoreWcfTelemetry` (`CoreXml.CoreWCF` meter/activity: `corexml.corewcf.operations`, `corexml.corewcf.duration`), and `XmlSecurityTelemetry` (`CoreXml.Security`). | Implemented | [PACKAGES.md](PACKAGES.md) |
| Zstandard transport | Compress pipes and reuse immutable entry frames on `.NET 11`. | Optional package | [CoreXml.Compression](../src/CoreXml.Compression/README.md) |
| XML and JSON | Convert bounded inputs with an explicit contract or conventions; ASP.NET Core bridge handles FHIR R4 directory messages. | Optional packages | [Json](../src/CoreXml.Json/README.md), [Json.AspNetCore](../src/CoreXml.Json.AspNetCore/README.md) |
| XML Cryptography & SOAP Message Security | Streaming UTF-8 Exc-C14N 1.0 / Inclusive C14N 1.0 & C14N 1.1 (`Utf8Canonicalizer`), bounded preflight, XMLDSig 1.1 (enveloped, enveloping, detached, multi-reference, W3C XPath Filter 2.0, `XmlKeyInfoMatcher`), XML Encryption 1.1 (AES-GCM + RSA-OAEP-SHA256 + ECDH-ES/HKDF), fail-closed `X509ChainTrustPolicy` + offline DER CRL validation, unified `IXmlAsyncReplayCache` / `BoundedXmlReplayCache`, privacy-safe `XmlSecurityAuditEvent` / `XmlSecurityTelemetry`, post-quantum `[Experimental("CXMLPQC001")]` ML-DSA / ML-KEM profiles, quarantined opt-in `CoreXml.Cryptography.Legacy`, ETSI XAdES / ASiC, standalone SAML 2.0, eDelivery AS4, and pre-dispatch CoreWCF middleware (IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, SwA/MTOM). | Optional packages | [CRYPTOGRAPHY.md](CRYPTOGRAPHY.md), [REGULATED-HARDENING.md](REGULATED-HARDENING.md) |
| XPath 1.0 / 2.0, XSD 1.0, Schematron, RELAX NG & DTD Infoset | Bounded `IsAotCompatible` evaluators and validators: W3C XPath 1.0 (`XPath`), W3C XPath 2.0 + opt-in 3.1 subset (`XPath2` with Schematron `xpath2`/`xpath3`), streaming W3C XSD 1.0 (`Schema`; XSD 1.1 `#965` deferred), ISO Schematron (`Schematron`), RELAX NG XML/Compact + NVDL (`RelaxNg`), and opt-in catalog-jailed DTD Infoset adapter (`DtdInfoset`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Catalogs, Linking, Trivia, SVG Sanitizer & ZIP/ASiC | Offline directory-jailed OASIS XML Catalogs 1.1 (`Catalogs`), bounded SSRF-safe XLink/XPointer (`Linking`), lossless red/green syntax tree and minimal-diff span patcher (`Trivia`), allowlist SVG 1.1/2 sanitizer (`Svg.Sanitizer`), bounded ZIP/OPC/OOXML/OCF/KMZ (`Packaging.Zip`), and ASiC-S/E (`Packaging.Asic`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Financial Services | Offline bounded subsets for XBRL 2.1/Taxonomy/DTS/Dimensions/iXBRL/OIM/Formula (`Xbrl`), streaming FpML 5.13/5.14 (`Fpml`), and ISO 20022 envelope/signing/catalog helpers (`Iso20022`). Synthetic fixtures only. | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Gov, Legal & Tax | Bounded subsets for EN 16931/Peppol/XRechnung/Factur-X/FatturaPA (`EInvoicing`), CRS/FATCA/CbC/SAF-T/IRS MeF (`TaxFiling`), Akoma Ntoso/LegalDocML (`LegalDocML`), and offline NIEM 5.2/6.0 IEPD & CTAS (`Niem`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Enterprise & B2B | Bounded subsets for OASIS genericode 1.0 & CVA 1.0 (`CodeLists`), offline WSDL 1.1/2.0 DTO/stub generator (`Wsdl`), and WS-ReliableMessaging 1.1/1.2 (`ReliableMessaging`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Publishing & Technical Docs | Bounded subsets for EPUB 3.3 (`Epub`), ONIX 3.0/3.1 / DITA 1.3–2.0 / DocBook 5.1–5.2 / JATS 1.4 / BITS 2.2 / Crossref 5.5.0 / DataCite 4.6 (`Publishing`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Aerospace, Defense & Mfg | Air-gapped bounded subsets for S1000D 4.1–6.0 (`S1000D`) and streaming STEP-XML AP242 / IPC-2581 / QIF 3.0 (`Manufacturing`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Geospatial & Mapping | Bounded subsets for GPX 1.1 (`Geospatial.Gpx`), KML 2.2–2.3/KMZ (`Geospatial.Kml`), GML 3.1–3.3 (`Geospatial.Gml`), and ISO 19115-3/19139 (`Geospatial.Metadata`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Media & Broadcast | Bounded subsets for TTML/IMSC/EBU-TT-D (`Media.TimedText`), MPEG-DASH MPD (`Media.Dash`), SMPTE IMF (`Media.Imf`), and EBUCore/BXF/SCTE 224 (`Media.Broadcast`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| Build Systems & Tooling | Trivia-preserving minimal-diff editors for MSBuild/`.slnx`/`.nuspec`/Maven POM (`BuildTools`) and safe `.resx`/XLIFF/Android XML (`Localization`). | Optional packages | [PACKAGES.md](PACKAGES.md) |
| `DataContractSerializer` parity | `DataContractXmlTypeInfoResolver` supporting `[DataContract]`, `[DataMember]`, `[CollectionDataContract]`, `[IgnoreDataMember]`, `[KnownType]`, `[EnumMember]`, `EmitDefaultValue`, `Order`, and `IsReference` (`XmlReferenceHandler.PreserveDataContract` / `PreserveDataContractIsReference`). | Implemented | [Contracts & Mapping](#contracts-and-mapping), [CONFORMANCE.md](CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences) |
| Streaming MTOM / XOP | `XmlMtomSerializer`, `XmlMtomPackageWriter`, `XmlMtomPackageReader`, streaming `XmlMultipartReader`, and `XmlXopLimits` (`StagingDirectory`) for streaming MIME `multipart/related` (`application/xop+xml`) packages with ephemeral AES-256-GCM encrypted disk spills (`XmlEncryptedTempFile`) and AOT-safe `XmlSerializerContext` overloads. | Implemented | [Reading & Writing](#reading-and-writing), [REGULATED-HARDENING.md](REGULATED-HARDENING.md) |
| `xml:id`, `xml:base` & XInclude 1.0/1.1 | `XmlId` / `XmlDocument.ValidateXmlIds`, `XmlBaseScope` / `XmlBaseUri`, and opt-in bounded XInclude 1.0/1.1 processing (`XmlIncludeProcessor`, `XmlIncludeOptions`, `IXmlIncludeResolver`). | Implemented | [Engines & Editions](#engines-and-editions) |
| IHE cross-gateway query fixtures | ITI-38 LeafClass, ObjectRef routing, consolidated PartialSuccess, errors and missing home through synthetic contracts. | Test coverage | [Fixtures](../tests/CoreXml.CoreWCF.Tests/Fixtures/Iti38/) |
| Fuzzing, Interop, BCL Parity & Samples | 11-target / 8-corpus SharpFuzz / in-process mutation fuzzing harness (`tools/CoreXml.Fuzzing`), permanent fuzz regression suite (`tests/CoreXml.FuzzRegressions`), real-world synthetic interop suite (`tests/CoreXml.Interop.Tests` covering Firely FHIR R4, CoreWCF/WCF, ISO 20022, SAML 2.0, XMLDSig, and OpenXML), differential BCL `System.Private.Xml` edge-case parity suite (`tests/CoreXml.BclParity.Tests`), and 6 runnable samples (`CoreXml.Samples.slnx`). | Test coverage | [ENGINEERING.md](ENGINEERING.md#fuzzing-and-security-audit-runbook), [CONFORMANCE.md](CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences), [samples/README.md](../samples/README.md) |
| `JsonDocument` / `JsonNode` & `[JsonExtensionData]` | [Read-only UTF-8 documents](#read-only-utf-8-documents) (`XmlDocument` / `XmlElementView`), [editable XML nodes](#editable-xml-nodes-corexmlnodes) (`XmlElementNode`, `XmlDocumentNode`, `XmlDeclarationNode`, `XmlNamespace`, `DeepEquals`, `XmlElementNodeExtensions`), streaming open wildcards (`[XmlAnyElement]` with optional `(name, namespace)` filters and `[XmlAnyAttribute]`), and `[XmlExtensionData]`. | Implemented | [Editable XML Nodes](#editable-xml-nodes-corexmlnodes) |
| Polymorphism & reference preservation | Root and nested allowlisted polymorphism (`WithDerivedTypes`, `[XmlPolymorphic]`, `[XmlDerivedType]`, `[XmlInclude]`, open generic derived-type binding, opt-in C# 15 `closed` hierarchy inference, `{urn:system-text-xml:polymorphism:v1}type`, `UseXsiTypeDiscriminator`, custom `TypeDiscriminatorAttribute`) plus `XmlReferenceHandler.Preserve`, `PreserveDataContract`, `PreserveDataContractIsReference`, and `IgnoreCycles`. | Implemented | [Derived Types & Cycles](#derived-types-and-cycles) |
| Native AOT and trimming | Package consumers and published smoke programs exercise selected contracts on `.NET 10` and `.NET 11`. Reflection paths retain trim/AOT warnings. | Tested scenarios | [PublishSmoke](../tests/CoreXml.PublishSmoke/), [ENGINEERING.md](ENGINEERING.md) |
| C# 15 unions & F# discriminated unions | XML union contract (`[XmlUnion]`, `Tagged` / `DiscriminatorAttribute` / `Unwrapped`, `XmlUnionTypeClassifier`, AOT-safe `XmlTypeInfo.CreateUnion<T>`). C# 15 `union` & custom `[Union]` reflection + source generation (`CXMLG006`); reflection-only F# DUs on `net10.0` & `net11.0` (zero compile-time `FSharp.Core` dependency). | Implemented | [ENGINEERING.md](ENGINEERING.md) |
| `.NET 11` / `C# 15` platform evolution | Multi-targeted `net10.0;net11.0` with `.NET 11` Runtime Async V2, zero-`#if` file-suffixed multi-targeting layout, memory-backed streams/sequences, C# 15 unions & closed hierarchies, `[UnsafeAccessor]` generated contracts, `PascalCase` naming, type-level ignore, open generic `[XmlConverter]`, `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128`, `IReadOnlySet<T>`, `[XmlExtensionData]`, `SerializeAsyncEnumerable`, and reusable `XmlWriterOptions` / `Reset`. | Implemented | [ENGINEERING.md](ENGINEERING.md#servicing-and-contract-review), [Reader conversions](ENGINEERING.md#reader-conversions-and-platform-audit) |

## Reading and Writing

Core entry points on `CoreXml.XmlSerializer`:

| Operation | Shape |
| --- | --- |
| Write string | `string Serialize<T>(T value, XmlSerializerOptions? options = null)` |
| Write UTF-8 bytes | `byte[] SerializeToUtf8Bytes<T>(T value, ...)` |
| Write buffer | `Serialize<T>(IBufferWriter<byte>, T, ...)` (options, context, or runtime `Type` overloads) |
| Write stream or pipe | `Serialize<T>(Stream, T, ...)`; `SerializeAsync<T>` accepts a `Stream` or `PipeWriter` |
| Read | `Deserialize<T>` accepts strings, spans and streams; `DeserializeAsync<T>` accepts a `Stream` or `PipeReader` |
| Root override | `XmlRootOverride` overloads on `Serialize`, `Deserialize`, `SerializeToNode`, `XmlElementNode.Deserialize<T>`, `XmlElementView.Deserialize<T>`, and `DeserializeAsyncEnumerable<T>` |
| Node / DOM helpers | `SerializeToNode<T>` produces an `XmlElementNode`; `XmlElementNode.Deserialize<T>`, `XmlDocumentNode.Deserialize<T>`, and `XmlElementView.Deserialize<T>` bind directly back to typed contracts |
| Streaming MTOM / XOP | `XmlMtomSerializer.Serialize` / `SerializeAsync` and `Deserialize` / `DeserializeAsync` (returning disposable `XmlMtomDeserializationResult<T>`) plus streaming `XmlMultipartReader` for MIME `multipart/related` (`application/xop+xml`) streams |

Ordinary object binding can lose mixed content, comments, processing instructions, and lexical structure; use `XmlElementNode` (ordered subtree member) or `XmlMixedContentInfo` (`TypedChoice` / `NodeList`) to preserve them. Opt-in `IXmlSerializable` support uses `XmlSerializableConverterFactory` (including `CreateAotSafe().Register<T>()` for trim/NativeAOT). Failed serialization can leave partial output — use an application-owned buffer when atomic output matters.

## UTF-8 Token and Buffer APIs

`CoreXml` ships zero-allocation, resumable low-level UTF-8 APIs alongside `XmlSerializer`:

- **`public ref partial struct Utf8XmlReader`** — resumable pull reader over `ReadOnlySpan<byte>` and `ReadOnlySequence<byte>` (`isFinalBlock` + `Utf8XmlReaderState`), configured via immutable `Utf8XmlReaderOptions` (`Edition`: `Xml10Edition.Fourth`/`Fifth`; `Version`: `XmlVersion.Xml10`/`XmlVersion.Xml11`; `MaxDepth` default `64`, `MaxNameLength` default `4096` UTF-8 bytes, `MaxAttributes` default `256`, optional `MaxNamespaceDeclarations`, `FragmentMode`). Exposes `{LocalName,Name,Prefix}ByteLength` and `TryCopy{LocalName,Name,Prefix}To` alongside `TryCopyValueTo`, SIMD scanning, strict RFC 3629 UTF-8 validation (including immediate rejection of invalid second bytes after `E0`/`ED`/`F0`/`F4`), BOM/encoding contradiction rejection, and mandatory DTD prohibition (`XmlProcessingFailureKind.DtdProhibited`).
- **`public sealed class Utf8XmlStartTag : IDisposable`** — reusable pooled start-tag buffer (`TryReadStartTag`, `ResolveNamespaces`, `TryGetAttributeValue`, `Element*Utf8`, `GetAttribute*Utf8`, `MaxBytes`, `ZeroBuffersOnDispose`) for streaming canonicalization and zero-copy start-tag inspection.
- **`public sealed class Utf8XmlWriter : IDisposable`** — synchronous UTF-8 writer over a borrowed `IBufferWriter<byte>`, configured with `XmlWriterOptions` (`XmlEdition`, `XmlVersion`, depth/name/attribute/`MaxNamespaceDeclarations`/document-byte quotas, namespace, lexical, and `FragmentMode` switches). Supports `StartElement`, `Attribute`, `Text`, `TextUtf8`, `AttributeUtf8`, `BinHex`, `Base64Value`, `CharacterReference`, `PredefinedEntityReference`, `EndElement`, `FullEndElement`, `Comment`, `ProcessingInstruction`, `CData`, `CDataSections`, `DocumentWhitespace`, `Utf8Preamble`, `XmlDeclaration`, `Xml10Declaration`, `AddInheritedNamespace` / `AddInheritedNamespaceUtf8`, pre-encoded `XmlEncodedText`, grammar-validated `WriteRawUtf8(ReadOnlySpan<byte>)`, `Complete`, `BytesWritten`, and reusable `Reset(...)`.
- **`public sealed class Utf8XmlStreamWriter : IDisposable, IAsyncDisposable`** — bounded async streaming writer over a borrowed `Stream` (staging budgets 1 B–1 MiB), supporting matching `XmlWriterOptions`, `AddInheritedNamespace*`, `XmlEncodedText`, `Reset(...)`, `CompleteAsync`, explicit `FlushAsync`, `BytesWritten`, and `CompletedWriteBytes`.
- **`XmlPooledBufferWriter` & `XmlPrefixedReadStream`** — bounded pooled buffer writer (`MaxBytes`, `TryReadFrom`, `TryReadFromAsync` over `Stream` and `PipeReader`) and replay stream.
- **SIMD text & whitespace helpers** — `XmlWhitespace.{CharSearchValues,Utf8SearchValues,IsAllXmlWhitespace}`, `XmlName.IsValidXmlChars`, and `XmlEncoding.CountUtf16Chars`.

Writers borrow their destination sink/stream (never flushing, closing, or disposing it on `Reset` or `Dispose`). Failures latch terminal state; earlier advanced bytes are not rolled back.

## Read-only UTF-8 documents

Use `CoreXml.Dom` to inspect a complete UTF-8 document without mapping it to a class. The separate namespace avoids ambiguity with `System.Xml.XmlDocument`.

```csharp
using CoreXml.Dom;

using var document = XmlDocument.Parse("<order xmlns='urn:shop'><item id='7'>A &amp; B</item></order>"u8);
foreach (XmlElementView item in document.RootElement.EnumerateElements())
{
    if (item.LocalName == "item" && item.NamespaceUri == "urn:shop")
        Console.WriteLine($"{item.GetAttribute("id")}: {item.GetInnerText()}"); // 7: A & B
}
```

`XmlDocument.Parse` accepts `ReadOnlySpan<byte>`, `ReadOnlyMemory<byte>`, `ReadOnlySequence<byte>`, `string`, and `Stream`; `ParseAsync` accepts `Stream` and `PipeReader` without closing them. Default limit is 16 MiB; exceeding quotas throws typed `XmlProcessingException` (`XmlProcessingFailureKind`). `XmlElementView` provides zero-allocation enumerators (`EnumerateElements`, `EnumerateAttributes`, `EnumerateNodes`), `LocalNameEquals`/`NamespaceUriEquals`, `RawUtf8Length`/`TryCopyRawUtf8`, `DeepEquals`, `WriteTo`, `ToElementNode()`, and `Deserialize<T>`.

## Editable XML nodes (`CoreXml.Nodes`)

`XmlElementNode` represents an owned, mutable XML element subtree with ordered mixed content (`XmlElementNode`, `XmlTextNode`, `XmlCDataNode`, `XmlCommentNode`, `XmlProcessingInstructionNode`) and standalone immutable attributes (`XmlAttributeNode`). `System.Xml.Linq`-style helpers include `XmlDocumentNode` (`XmlDeclarationNode` + prolog/epilog nodes), `XmlNamespace` (`ns + "local"`), `DeepEquals`, `Deserialize<T>`, and `XmlElementNodeExtensions`.

- **Mapped subtree members:** `[XmlElement("text")] public XmlElementNode? Narrative { get; set; }` snapshots exact child order and effective namespace bindings under a shared `MaxCharactersInDocument` namespace-copy budget (see [OrderedSubtreeTests.cs](../tests/CoreXml.Tests/OrderedSubtreeTests.cs)).
- **Open wildcards:** Public read-write `List<XmlElementNode>` / `List<XmlAttributeNode>` properties decorated with `[XmlAnyElement(name, ns)]` (repeatable), catch-all `[XmlAnyElement]`, and `[XmlAnyAttribute]` capture unknown content incrementally on both buffered and async streaming paths. Declared names win; wildcard elements emit after declared children (interleaving with declared children is not preserved). `XmlSchemaProjection.Export` rejects wildcard owners.

## Contracts and Mapping

- Public properties map by default; opt fields in with `[XmlIncludeMember]` or `[XmlElement]`.
- Element namespaces default to **empty** (not the root namespace). Set `Namespace` explicitly on child elements when required.
- Primary attributes live in `CoreXml.Serialization`; for migration ergonomics, BCL `System.Xml.Serialization` member attributes (`[XmlArray]`, `[XmlArrayItem]`, `[XmlChoiceIdentifier]`, `[XmlEnum]`, `[XmlText]`, `[XmlNamespaceDeclarations]`), opt-in `[DefaultValue]` (`ApplyDefaultValuesOnRead`), and `DataContractXmlTypeInfoResolver` are honored. See [CONFORMANCE.md](CONFORMANCE.md#bcl-systemxml-parity-and-intentional-divergences) for intentional divergences.

## Collections and Dictionaries

| CLR shape | Wire shape |
| --- | --- |
| Arrays, `List<T>`, sets, queues, stacks (and concurrent/immutable variants) | Enclosing member element with unqualified `<Item>` children (customizable via `[XmlArray]` / `[XmlArrayItem]`, or unwrapped siblings via `[XmlElement(IsUnwrapped = true)]`) |
| `LinkedList<T>` | Root `LinkedList` with unqualified `Item` children |
| `string`-key dictionaries (`Dictionary`, `IDictionary`, `IReadOnlyDictionary`, `IImmutableDictionary`) | Unqualified `Entry` elements with a key attribute and one `Value` element (duplicate keys reject on read) |

## Scalars

Invariant culture lexical forms:

- **Integers & extended numerics:** `sbyte`–`ulong`, `Int128`/`UInt128`, `BigInteger`, `Complex` (`FormatException` on malformed, `OverflowException` on out-of-range).
- **Floating:** `float`, `double`, `decimal`, `Half`, plus `.NET 11` `BFloat16`, `Decimal32`, `Decimal64`, `Decimal128` (zero `XmlConvert` runtime calls; W3C XSD special values `INF`, `-INF`, `NaN`, `-0`).
- **Booleans, text, networking & QNames:** `true`/`false` (XSD lexical forms on read), `string`, `char` (decimal code point), `Rune`, exact enum member names or `[XmlEnum]` (flags combined with whitespace; see [EnumWireContractTests.cs](../tests/CoreXml.SourceGeneration.Tests/EnumWireContractTests.cs)), `Guid`, `Uri`, `Version`, `IPAddress`, `IPNetwork`, `IPEndPoint`, `CultureInfo`, `TimeZoneInfo`, `XmlQualifiedName`, `XmlExpandedName`.
- **Date/time & binary:** `DateTime`/`DateTimeOffset`, `TimeSpan`, `DateOnly`, `TimeOnly`; `byte[]`/`Memory<byte>`/`ReadOnlyMemory<byte>`/`ArraySegment<byte>` as Base64 (or opt-in `XmlHexBinary`).

## Nil and Null Semantics

- `xsi:nil="true"` / `"1"` unbinds to `null` for nullable members and throws `InvalidOperationException` for non-nullable value types.
- Write omission is controlled by `IgnoreNullValues`, `DefaultIgnoreCondition`, and per-property `[XmlIgnore(Condition = ...)]`. Empty text is not nil.

## Layout and Formatting

| Option | Values | Default |
| --- | --- | --- |
| `WriteIndented` | `bool` | `false` |
| `IndentCharacter` | space or tab | space |
| `IndentSize` | `0`–`127` | `2` |
| `NewLine` | LF or CRLF | `Environment.NewLine` |

Applies to serializer-known element-only content; respects `xml:space="preserve"` and leaves converters, scalars/nil, and `XmlText` hosts unformatted.

## Constructors, Initialization and Required Members

Supports explicit argument-array factories, post-creation assignments, lone-by-value constructor discovery, optional parameter defaults, `[XmlConstructor]` (public and attributed inaccessible via `[UnsafeAccessor]`), `in`/`ref`/`ref readonly`/`out` parameters, inherited hierarchies, `init`-only members (opt-in seed preservation via `PreserveInitOnlyPropertyDefaults`), `RespectRequiredConstructorParameters`, and `RespectNullableAnnotations`. Explicit `[XmlRequired]` remains authoritative for XML presence.

## Async Streaming (Bounded Profile)

- **Single object or collection:** `DeserializeAsync<T>` / `SerializeAsync<T>` over `Stream` or `PipeReader`/`PipeWriter` (DTDs off, positive character quotas).
- **Sequences:** `SerializeAsyncEnumerable<T>` and `DeserializeAsyncEnumerable<T>` handle both scalars and complex objects in `WrappedDocument` (default) or `0x1E` `FramedDocuments` mode, plus nested `IAsyncEnumerable<T>` properties. Streams stay open; cancellation does not roll back partial output.

## Engines and Editions

- **XML 1.0 & XML 1.1:** `XmlSerializerOptions.XmlEdition` (`Fourth` / `Fifth`, default `Fifth`) and `XmlVersion` (`Xml10` / `Xml11` with Namespaces 1.1) across serializer, readers, writers, and DOM.
- **Bounded external DTDs:** Disabled by default; opt in via `ExternalDtdResolver` (`IXmlExternalResourceResolver`) + `XmlExternalDtdLimits`.
- **Encodings:** UTF-8 and UTF-16 built in; opt-in legacy/`EncodingProvider` via `AllowAdditionalEncodings` and `EncodingProvider`.
- **`xml:id`, `xml:base`, and XInclude:** `XmlId` / `XmlDocument.ValidateXmlIds`, `XmlBaseScope` / `XmlBaseUri`, and opt-in `XmlIncludeProcessor` (XInclude 1.0/1.1).

## Derived Types and Cycles

Register derived types with `[XmlDerivedType]`, `[XmlInclude]`, `WithDerivedTypes`, or opt-in C# 15 `[XmlPolymorphic(InferClosedTypePolymorphism = true)]`. Default root discriminator is `{urn:system-text-xml:polymorphism:v1}type`; for nested values choose either `UseXsiTypeDiscriminator = true` (`xsi:type`) or `TypeDiscriminatorAttribute = new XmlExpandedName(...)`.

Object identity / cycle handling via `XmlSerializerOptions.ReferenceHandler`:
- `XmlReferenceHandler.Preserve` (`id`/`ref` in `urn:system-text-xml:references:v1`).
- `PreserveDataContract` / `PreserveDataContractIsReference` (`z:Id`/`z:Ref`).
- `IgnoreCycles` (`xsi:nil` on active cycle without identity restoration).

## SOAP and Healthcare Examples

These synthetic messages illustrate specific contracts and failure modes. Check the endpoint's binding, quotas, schema, and trust policy before use.

- SOAP headers, faults and WSDL: [generated clients](../tools/WsdlInterop/README.md)
- XUA claims and [signature verification in a test host](../tools/XuaVerification/README.md)
- ITI-55 discovery and deferred callbacks
- XCA and XCDR metadata and [document streaming harness](../tools/DocumentStreaming/)
- [C-CDA checks](../tools/CcdaValidation/README.md), [MHD retrieval](../tools/MhdRetrieval/README.md), and FHIR directory validation

## Limits and Known Gaps

- Core `XmlSchemaProjection.Export` projects flat single-namespace write contracts only and rejects wildcards/extension data. Use [CoreXml.Schema](../src/CoreXml.Schema/README.md) for streaming W3C XSD 1.0 (XSD 1.1 `#965` deferred) and [CoreXml.Schematron](../src/CoreXml.Schematron/README.md) for ISO Schematron.
- Reflection-capable paths retain trimming/AOT warnings; generated `XmlSerializerContext` paths are the trim/AOT route within tested contracts.
- `0.4.0` pre-1.0 release notes, `0.5.0`–`0.8.0` milestones (opt-in fast-path diagnostics & observability, schema-first XSD codegen, continuous fuzzing/interop expansion, internal modularity), `1.0` PublicAPI freeze, and core `CS1591` docs are tracked in [CHANGELOG.md](../CHANGELOG.md), [ENGINEERING.md](ENGINEERING.md), and [GitHub issues](https://github.com/ChaseDRedmon/CoreXml/issues).
