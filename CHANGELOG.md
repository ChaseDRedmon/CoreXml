# Changelog

All notable changes to `System.Text.Xml` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Changed
- HTTP and MVC XML handling streams encoded data and checks byte order marks, character sets and XML declarations. See the [transport rules](src/System.Net.Http.Xml/README.md#encoded-input-and-output).
- The streaming reader can parse contiguous, unescaped UTF-8 `int`, `long` and `decimal` values up to 128 bytes without temporary strings. CoreWCF reuses attributes decoded during quota checks. [Measurements](docs/PERFORMANCE.md) cover both runtimes.
- The CoreWCF adapter checks message versions, operation layouts and reader quotas. Review [wire behavior and package requirements](src/System.Text.Xml.CoreWCF/README.md) before upgrading.
- The build and verification workflows select .NET SDK 11.0.101 with the 11.0.1 runtime. The dual-target smoke consumer checks the exact patch on deployment.

### Added
- Optional [Zstandard pipe adapters](src/System.Text.Xml.Compression/README.md) on .NET 11 and [XML and JSON conversion](src/System.Text.Xml.Json/README.md) with a [FHIR directory HTTP bridge](src/System.Text.Xml.Json.AspNetCore/README.md).
- [Synthetic SOAP and healthcare examples](docs/FEATURES.md#soap-and-healthcare-examples) for discovery, document exchange, metadata and assertion verification.
- **Milestone P7A — `.NET 11` multi-targeting & Runtime Async V2 (`#130`):**
  - Pinned `.NET 11.0.100` GA SDK in `global.json` and multi-targeted all four runtime packages (`System.Text.Xml`, `System.Net.Http.Xml`, `System.Text.Xml.AspNetCore`, `System.Text.Xml.CoreWCF`) to `net10.0;net11.0` with `runtime-async=on` scoped strictly to `net11.0` (`117` runtime-async methods and `0` compiler `AsyncStateMachineAttribute` structs in `System.Text.Xml.dll`, reducing assembly size by `-18.2%`; `-28.0%` in `System.Net.Http.Xml.dll`; `-12.5%` in `System.Text.Xml.AspNetCore.dll`).
  - Migrated `System.Text.Xml.SourceGeneration` to `Microsoft.CodeAnalysis.CSharp` `5.3.0` (`EnforceExtendedAnalyzerRules=true`, `AnalyzerReleases.*.md`, `RS1024` fixes) so the single `net10.0` analyzer asset works across both `.NET 10.0.300` (Roslyn `5.6.0`) and `.NET 11.0.100` (Roslyn `5.12.0`) compiler hosts.
  - Verified dual-SDK package-only consumers (`net10.0` on SDK `10.0.300` and `net11.0` on SDK `11.0.100`), zero-warning Trimmed & NativeAOT execution on both `net10.0` and `net11.0` (`AotGate`), PE metadata / yielding suspension tests (`RuntimeAsyncVerificationTests`), and controlled `net11.0` runtime-async vs. conventional lowering benchmarks.
- **Milestone P6 — Stable 1.0 readiness (`#515`–`#518`, `#522`):**
  - Overhauled `System.Text.Xml.SourceGeneration` with `CompilationSymbolCache`/`BindingCache`/`ModelFactsCache` caching and a declarative `ref struct`-scoped `SourceWriter` (`#522`), plus hot-path static `ThrowHelper` migration across core readers/writers/serializers for JIT inlining.
  - Added full-graph streaming `PipeWriter` serialization with bounded `FlushThreshold` backpressure across `ReflectionFastWrite.Streaming` and `XmlSerializerGenerator.PipeStream` (`#515`).
  - Split oversized core partial files into cohesive modules and consolidated shared UTF-8 / XML name validation primitives into `Utf8XmlPrimitives` and `XmlNameCharacters` (`#516`).
  - Enabled `<IsAotCompatible>true</IsAotCompatible>` on `System.Text.Xml`, `System.Net.Http.Xml`, and `System.Text.Xml.AspNetCore` (plus trim/AOT analyzers on `System.Text.Xml.CoreWCF`), made all `XmlSerializerContext` overloads warning-free under trim/AOT, and added a strict zero-warning Trimmed + NativeAOT execution gate (`tests/System.Text.Xml.PublishSmoke/AotGate.csproj`) (`#517`).
  - Enabled `Microsoft.CodeAnalysis.PublicApiAnalyzers` (`5.6.0`) with frozen `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt` baselines across all four shipping runtime packages, annotated all `System.Text.Xml.Internal.*` compiler helpers with `[EditorBrowsable(EditorBrowsableState.Never)]`, enforced `CS1591` XML docs on `System.Net.Http.Xml`, `System.Text.Xml.AspNetCore`, and `System.Text.Xml.CoreWCF`, enabled built-in `.NET 10` SDK SourceLink (`PublishRepositoryUrl`, `EmbedUntrackedSources`, `ContinuousIntegrationBuild` on CI), and documented the `net10.0` LTS TFM policy (`#518`).
- **Milestone P9 — Streaming deserialization & direct CoreWCF bridging (`#505`–`#508`, PRs `#509`–`#513`):**
  - Overhauled `StreamingDeserializer` to zero-overhead UTF-8 struct frames and enabled per-token multi-segment SIMD scanning in `Utf8XmlReader` (`#505`).
  - Added compiled unwrapped pull readers (`ReflectionFastRead.Compiled`), zero-copy `[XmlText] byte[]` Base64 fast paths (reflection + source-gen), and a bounded `<= 128 KiB` known-`ContentLength` contiguous `ArrayPool<byte>` fast path in `System.Net.Http.Xml` (`#506`).
  - Enabled direct fast-mode eligibility for multi-namespace contracts in CoreWCF `StxXmlSerializer`, routed binary properties through `CoreXmlWriter.WriteBase64`/`CoreXmlReader.ReadContentAsBase64`, and replaced dictionary namespace scoping in `CoreUtf8XmlWriter` with flat depth-indexed frames (`#507`).
  - Added `XmlSerializerContext.TrySerialize(Type, object?, CoreXmlWriter)` / `TryDeserialize(Type, CoreXmlReader, out object?)` with JIT-compiled reflection (`ReflectionFastWrite.CoreWriter` / `ReflectionFastRead.CoreReader`) and compile-time source-generated adapters (`XmlSerializerGenerator.CoreWriter` / `CoreReader`) over pooled `XmlDictionaryCoreXmlWriter` / part-scoped `XmlDictionaryCoreXmlReader` with `XmlDictionaryString` atom caching (`#508`).
  - Published immutable controlled Release P9 E2E benchmark CSVs (`docs/evidence/p9-*.csv`) showing STX Source-Gen beating Native `System.Xml` on **38/38** workloads and STX Reflection on **37/38** workloads.
- **Milestone P8 — Healthcare interoperability contracts & E2E benchmarks (`#485`–`#487`):**
  - Added `[XmlElement(IsUnwrapped = true)]` unwrapped repeated sibling collections across reflection, fast paths, source generation, and CoreWCF.
  - Added zero-allocation SIMD UTF-8 `byte[]` Base64 encoding/decoding across `FastUtf8Buffer`, `FastXmlReader`, `ReflectionFastWrite.Compiled`, and `System.Text.Xml.SourceGeneration`.
  - Added synthetic clean-room healthcare interoperability contracts (`benchmarks/System.Text.Xml.Healthcare.Contracts`) and full ASP.NET Core / CoreWCF SOAP 1.2 / `HttpClient` E2E benchmarks for TEFCA/QHIN (`ITI-55`, `ITI-38`, `ITI-39`, `ITI-80`), Carequality (C-CDA R2.1 + XUA SAML 2.0), and Sequoia Project FHIR R4 Directory (`application/fhir+xml`).
- **Core codebase consolidation & restructuring (`#488`–`#491`):**
  - Organized `src/System.Text.Xml` into dedicated `Readers/`, `Writers/`, `Text/`, `Dtd/`, `Schema/`, `Serialization/`, and `Internal/{Conformance,FastPath,Reader,Writer}/` namespaces/folders and consolidated overlapping primitives, byte/text readers, and writer implementations.
- **Consolidated two-tier buffered & streaming architecture (`#456`–`#461`):**
  - Native UTF-8 `Utf8XmlWriter` + pre-encoded `XmlEncodedText` literals and zero-allocation `ref struct` pull reader (`Utf8XmlReader`).
  - Incremental streaming `XmlSerializer.SerializeAsync(PipeWriter/Stream)` and resumable chunked `XmlSerializer.DeserializeAsync(PipeReader/Stream)`.
  - Direct UTF-8 reflection/metadata read & write fast paths (`ReflectionFastWrite` / `ReflectionFastRead`) with lazy JIT-only `DynamicMethod` delegates, dense escaping, and SIMD Unicode/entity decoding.
  - Root-namespace generated `TrySerialize`/`TryDeserialize` fast paths in `System.Text.Xml.SourceGeneration`.
- **HTTP client extensions (`#10`):**
  - `System.Net.Http.Xml`: `XmlContent`, `HttpContentXmlExtensions` (`ReadFromXmlAsync`, `ReadFromXmlAsAsyncEnumerable`), and `HttpClientXmlExtensions` (`GetFromXmlAsync`, `PostAsXmlAsync`, `PutAsXmlAsync`, `PatchAsXmlAsync`, `GetFromXmlAsAsyncEnumerable`) with strict charset/BOM handling and `XmlSerializerContext` / `XmlTypeInfo<T>` overloads.
- **E2E performance hotspot resolutions (`#475`–`#477`):**
  - Chunked UTF-8 streaming fast writer for `>16 KiB` `XmlSerializer.SerializeAsync(PipeWriter/Stream)` (`#475`), raising `1 MiB` / `10 MiB` ASP.NET Core streaming GET throughput to `623–634 MiB/s` (`2.82×–3.08×` Native) at `0.08×–0.10×` allocations.
  - `[XmlArrayItem]` fast-path read/write emission in `System.Text.Xml.SourceGeneration` (`#476`), including SOAP same-namespace suppression and namespace propagation.
  - Optimized CoreWCF `XmlDictionaryReader`/`XmlDictionaryWriter` UTF-8 bridges (`#477`) with `>1 MiB` large-buffer pooling, `XmlUTF8TextWriter` raw inner XML streaming (with WS-Security `StartCanonicalization` and prefix-scope guards), and pooled `IXmlTextWriterInitializer` + `WriteNode` reading.
- **ASP.NET Core & CoreWCF adapters (`#460`):**
  - `System.Text.Xml.AspNetCore`: `PipeReader`/`PipeWriter` input & output formatters (`Request.BodyReader` / `Response.BodyWriter`), full object graph support, and `XmlSerializerContext` registration via `AddSystemTextXmlFormatters(context)`.
  - `System.Text.Xml.CoreWCF`: `[UseSystemTextXml(typeof(TContext))]` source-generated context support and pooled zero-`MemoryStream` UTF-8 bridges (`net10.0;net11.0`).
- **E2E integration benchmark harness (`#461`):**
  - `benchmarks/System.Text.Xml.IntegrationBenchmarks` comparing Native `System.Xml`, STX Reflection, and STX Source-Gen across Kestrel ASP.NET Core MVC and CoreWCF SOAP pipelines with isolated Peak RSS (`VmHWM`) and `--e2e-verify` CI gate.
- **Dedicated Conformance & Integration test projects:**
  - `tests/System.Text.Xml.Conformance.Tests` (159 spec-derived XML 1.0 Fourth & Fifth Edition tests).
  - `tests/System.Text.Xml.Integration.Tests` (full-pipeline round-trips across all buffered/streaming tiers + real two-host Kestrel ASP.NET Core integration tests) and two-host CoreWCF SOAP integration tests.
- **Code quality & packaging hygiene:**
  - Solution-wide `Meziantou.Analyzer` `3.0.346` with `TreatWarningsAsErrors=true` and `0 Warning(s) / 0 Error(s)`.
  - Root `LICENSE` (MIT), `THIRD-PARTY-NOTICES.md`, `SECURITY.md`, `CONTRIBUTING.md`, and packable `System.Text.Xml.AspNetCore` with centralized NuGet metadata.

## [0.1.0-preview.1] - Unreleased (Pre-release baseline)
- Initial XML 1.0 Fourth & Fifth Edition owned reader/writer foundation, reflection serializer, Roslyn source generator (`[XmlSerializable]`), UTF-8 token APIs, and local package verification workflow.
