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
