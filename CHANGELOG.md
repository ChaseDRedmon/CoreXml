# Changelog

All notable changes to `System.Text.Xml` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- **Consolidated two-tier buffered & streaming architecture (`#456`–`#461`):**
  - Native UTF-8 `Utf8XmlWriter` + pre-encoded `XmlEncodedText` literals and zero-allocation `ref struct` pull reader (`Utf8XmlTokenReader`).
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
