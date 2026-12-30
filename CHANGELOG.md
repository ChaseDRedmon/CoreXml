# Changelog

All notable changes to `CoreXml` are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.4.0] - 2026-12-30

Pre-1.0 `0.4.0` release of the `CoreXml` ecosystem (**52 `src/*` projects**, **51 packable NuGet packages**: 50 on `net10.0`, all 51 including `net11.0`-only `CoreXml.Compression` on `net11.0`; **59 active NUnit 5 / MTP test suites** + **6 runnable samples**). All shipped assemblies are strong-name signed (`PublicKeyToken=cb1b1974a756f606`) with zero `unsafe` blocks in `src/`.

### Security
- **NIST SP 800-53 SC-4 Memory Scrubbing & Encrypted Disk Spills (`#1457`–`#1459`, `#1466`, `#1474`; PRs `#1468`, `#1471`, `#1475`):**
  - Added centralized `CoreXml.Internal.ZeroingArrayPool` (`[EditorBrowsable(EditorBrowsableState.Never)]`) invoking full-array `CryptographicOperations.ZeroMemory` before `ArrayPool<byte>.Return(..., clearArray: false)`, closing oversized (`>16 MiB` / `>1 GiB`) pool clearing gaps and resisting JIT dead-store elimination, backed by a strict single-site `CXMS001` exemption in `CoreXml.InternalAnalyzers`.
  - Replaced `MemoryPool<byte>.Shared` in `AsyncStreamRead` `Pipe` buffering with a zeroing memory pool (`ZeroingMemoryPool`) and banned `MemoryPool<T>.Shared` in `src/BannedSymbols.txt`.
  - Added `CoreXml.Internal.XmlEncryptedTempFile` (ephemeral per-file AES-256-GCM encryption at rest, `FileShare.None`, restrictive `0700` private staging directory, configurable `StagingDirectory` on `XmlXopLimits`/`SoapAttachmentLimits`/`As4Limits`, and zero-overwrite on dispose) across MTOM, AS4, and SOAP attachment disk spills.
  - Zeroed residual payload/scratch slices on `Reset()` (and `RemovePrefix()`) in `Utf8XmlStreamWriter`, `Utf8XmlWriter`, `CoreXml.Json.TranscodeSession`, and `ZstdXmlDirectoryBuilder`, and added opt-in `FastUtf8Buffer(Span<byte> initialBuffer, bool zeroInitialBufferOnDispose)` for sensitive stack-allocated buffers.
- **PKI Chain Trust, Unified Async Replay Protection & Privacy-Safe Telemetry (`#1460`–`#1462`; PRs `#1470`, `#1471`):**
  - Added fail-closed `X509ChainTrustPolicy` and `X509ChainTrustPolicyOptions` in `CoreXml.Cryptography` (custom root trust by default, anti-SSRF local anchor gating before online CRL/OCSP checks, `DisableCertificateDownloads = true`, strict offline DER CRL validation via `X509OfflineCrlValidator`, intermediate CA RSA >= 2048 / NIST curve checks, EKU/KeyUsage/Subject/DNS/URI SAN checks, `TimeProvider` + `ClockSkew`, and bounded leaf-cache eviction).
  - Added unified `IXmlAsyncReplayCache` / `BoundedXmlReplayCache` / `XmlReplayCheckOutcome` in `CoreXml.Cryptography` with backward-compatible async default interface methods and adapters in `CoreXml.CoreWCF.Security` (`AsyncXmlReplayCacheAdapter`) and `CoreXml.As4` (`AsyncAs4ReplayCacheAdapter`), fail-closed default `As4ValidationOptions.ReplayCache`, and `Saml2FailureKind.ReplayDetected` + `MaxAssertionLifetime` + `ReplayCache` in `CoreXml.Saml2`.
  - Added privacy-safe, low-cardinality, non-PHI `XmlSecurityAuditEvent` / `XmlSecurityTelemetry` (`ActivitySource`/`Meter` `"CoreXml.Security"`), enriched `SoapSecurityAuditEvent` + `SoapSecurityTelemetry`, and zero-crypto-dependency `FhirDirectoryAuditEvent` / `FhirDirectoryTelemetry` (`"CoreXml.Json.AspNetCore"`).
- **Error Scrubbing, Strict Profile Guidance, Compression Bounds & Hardening Guide (`#1463`–`#1465`, `#1467`; PR `#1471`):**
  - Scrubbed untrusted wire-value interpolation in exceptions across `DataContractConverters`, `DataContractFastEnum`, `XmlXopCid`, `WsAddressing10`, `XmlMtomPackageReader`, and `XmlEncodingTranscoder`, and added `CoreXmlOptions.IncludeDetailedErrorMessages` (default `false`) in `CoreXml.AspNetCore`.
  - Extended `CXML9001` (`XmlCryptoLifecycleAnalyzer`) and `XmlCryptoLifecycleCodeFixProvider` to warn on omitted/`null` Stage-2 (`RSA-2048` / `P-256`) profile defaults across `XuaSamlValidationOptions`, `Saml2VerificationOptions`, `WsSecuritySoapValidationOptions`, and `SoapAttachmentValidationOptions`.
  - Added `ZstandardPipeReader.DefaultMaxDecompressedBytes` (`16 MiB`) with 1/2/3-argument constructors (preserving 4/5-argument binary compatibility), constant-time `CryptographicOperations.FixedTimeEquals` in `ZstdXmlDirectoryStore`, and BREACH/CRIME guidance.
  - Updated `SECURITY.md` and added [`docs/REGULATED-HARDENING.md`](docs/REGULATED-HARDENING.md) documenting managed .NET SC-4 memory boundaries, library vs. host/OS controls, and explicit non-certification disclaimers.

### Added
- **Real-World Interop Parity Suite & Firely FHIR R4 Benchmarks (`#1452`; PR `#1472`):**
  - Added `tests/CoreXml.Interop.Tests` (synthetic fixtures covering Firely FHIR R4 SDK, CoreWCF/WCF `DataContract`, ISO 20022, SAML 2.0, XMLDSig, and OpenXML parity; wired into `CoreXml.slnx` and CI).
  - Added `benchmarks/CoreXml.Fhir.Benchmarks` comparing `Hl7.Fhir.R4` (`System.Xml`) against `CoreXml`'s Firely POCO bridge (`CoreXmlFirelyXmlEngine`), source-generated, and reflection serializers (**6.50×–7.95×** faster deserialization with **91.9%–93.3%** fewer allocations; **2.00×–2.37×** faster serialization with **96.8%–97.1%** fewer allocations on `Patient`, `Bundle-50`, and `Bundle-250`).
- **Runnable Samples Suite, 3-Tier Package Taxonomy & Migration Guides (`#1443`–`#1445`; PR `#1473`):**
  - Added `CoreXml.Samples.slnx`, `samples/README.md`, and 5 new runnable `net10.0;net11.0` samples (`CoreXml.AspNetCore.Sample`, `CoreXml.CoreWCF.WsSecurity.Sample`, `CoreXml.CryptoAndVerticals.Sample`, `CoreXml.NativeAot.Sample`, `CoreXml.Streaming.Sample`) alongside `CoreXml.CoreWCF.Sample`.
  - Defined 3 explicit package tiers across all 51 packable `.csproj` descriptions, tags, READMEs, and `docs/PACKAGES.md`: **10 Core Tier**, **19 Preview Platform & Protocol Companions**, and **22 Preview Domain Vertical Companions**.
  - Added side-by-side Before/After migration guides in [`docs/MIGRATION.md`](docs/MIGRATION.md) and expanded migration analyzers/code fixes (`CXML3001`/`CXML3004` local & target-typed `new`, `CXML3010` `XElement`/`XDocument.Load(Stream)` & `XName.Get`, `CXML3011` read-only `XmlDocument.Load`/`LoadXml`, `CXML6008` additional `SignedXml`/`EncryptedXml` URIs; **145 `CXML*` + 11 `CXMLG*` rules**, **87 automated code fixes**).
- **Pre-Deployment Release Checklist (`#1485`):** Added 10-stage command-backed release verification runbook in [`docs/RELEASE-CHECKLIST.md`](docs/RELEASE-CHECKLIST.md).

### Fixed
- Fixed `DataContract` `ArrayOfNullableOf<T>` XML element naming/namespace wire parity discovered by `CoreXml.Interop.Tests` (`#1452`; PR `#1472`).
- Fixed `XmlMtomPackageReader` in-memory attachment reference-counting/disposal edge case (`TryOpenAttachment` / `RefCountedMemoryStream`, `#1471`).
- Fixed `CXML6008`/`CXML6007` FixAll multi-URI rewriting with `EnsureUsingDirective` via `XmlCryptographyFixAllProvider` (innermost-first rewrites + `DocumentId` resolution), cross-platform macOS `X509ChainTrustPolicyTests` revocation status acceptance, dynamic `.csproj` `<Description>` parsing in `tools/stx-workflow`, `AotGate` strict classical SAML 2.0 alignment, and deterministic zero-allocation / streaming CI test stability (`#1485`).

### Changed
- Updated Rust workflow/benchmark crates (`libc 0.2.192`, `serde_json 1.0.157`, `sha2 0.11.3`, `quick-xml 0.43.0`, `zip 9.10.0`) and NuGet packages (`Meziantou.Analyzer 3.0.359`, `Microsoft.AspNetCore.Mvc.Testing 10.0.16`, `Microsoft.AspNetCore.WebUtilities 10.0.16`) across all lockfiles (`#1476`–`#1484`; PR `#1486`).

## [0.3.0] - 2026-12-27

Pre-1.0 `0.3.0` release of the `CoreXml` ecosystem (**52 `src/*` projects**, **51 packable NuGet packages**: 50 on `net10.0`, all 51 including `net11.0`-only `CoreXml.Compression` on `net11.0`). All shipped assemblies are strong-name signed (`PublicKeyToken=cb1b1974a756f606`) with zero `unsafe` blocks in `src/`.

### Added
- **Full SourceGen, DataContract & Reflection Fast-Path Parity (`#1347`–`#1351`; PRs `#1371`, `#1372`, `#1374`–`#1377`):**
  - Extended `CoreXml.SourceGeneration` direct UTF-8 `TrySerialize`/`TryDeserialize`/`CoreReader`/`CoreWriter` fast paths to cover all extended scalars (`char`, `Half`, `Int128`, `UInt128`, `DateOnly`, `TimeOnly`, `Uri`, `Version`, `XmlHexBinary`, `Memory<byte>`, `ReadOnlyMemory<byte>`, and `.NET 11` `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128`), `[Flags]` and wide enums (`>256` members, `ulong > long.MaxValue`, non-ASCII `[XmlEnum]`), set/collection containers (`HashSet<T>`, `ISet<T>`, `IReadOnlySet<T>`, `Collection<T>`, `ImmutableArray<T>`, `IReadOnlyCollection<T>`) with nullable reference/value collection items (`List<int?>`, `Order?[]?`), mapped fields, compile-time naming policies (`CamelCase`/`SnakeCase`/`KebabCase`), `WhenWritingDefault`/`Never`, `[XmlUnmappedMemberHandling]`, `internal` models, root scalars/collections, and `DataContract` fast-path parity (enums, `DateTimeOffset`, extended scalars, modern collections, `init`-only setters).
- **Polymorphic, C# 15 `closed`, Choice, Union & Value-Type Fast Paths (`#1352`–`#1355`; PRs `#1370`, `#1379`, `#1383`, `#1385`, `#1387`–`#1392`):**
  - Added direct UTF-8 fast paths in Reflection and SourceGen for polymorphic hierarchies (`[XmlPolymorphic]`/`[XmlDerivedType]`/`[XmlInclude]`/`[KnownType]`/`xsi:type`/C# 15 `closed` hierarchies), choice properties & heterogeneous `[XmlArrayItem(typeof(...))]` collections, C#/F# discriminated unions (`[Union]`/`[XmlUnion]`), zero-boxing user `struct` / `readonly record struct` DTOs (root, nested, nullable, and collection items), nested positional records & parameterized constructors with child objects/collections, and `ValueTuple<...>` / `Tuple<...>` / `KeyValuePair<K, V>`.
- **Inline Dictionaries, Modern Collections & Modern BCL Scalars (`#1356`–`#1357`; PRs `#1369`, `#1373`, `#1380`, `#1382`, `#1384`, `#1386`):**
  - Accelerated inline `Dictionary<string, T>` / `IReadOnlyDictionary<string, T>` properties directly on Tier-1 Reflection, SourceGen, and DataContract fast paths.
  - Added built-in `CollectionShape` and fast-path support for `FrozenSet<T>`, `FrozenDictionary<string, TValue>`, and `ReadOnlyCollection<T>`.
  - Added built-in lexical parsing/formatting and fast-path support for `BigInteger`, `System.Text.Rune`, `IPAddress`, `IPNetwork`, `IPEndPoint`, `TimeZoneInfo`, `CultureInfo`, `Complex`, `ArraySegment<byte>`, `XmlQualifiedName`, and `XmlExpandedName`.
- **Leaf Converter & Option Bailout Cliff Elimination (`#1358`; PRs `#1378`, `#1381`, `#1393`):**
  - Eliminated whole-model fast-path bailouts for leaf `[XmlConverter]` members, NativeAOT interpreted `ReflectionFastRead`, `PropertyNameCaseInsensitive`, `UseCollectionPropertyNameAsItemName`, `RespectNullableAnnotations`, and `ApplyDefaultValuesOnRead`.
- **O(1) Input Route Classifier, Tier-1 XML Declaration Support & Precomputed Option Flags (`#1437`, `#1440`, `#1441`, `#1442`):**
  - Added `XmlInputRouteClassifier` (`FastUtf8Eligible` / `GeneralUtf8Only` / `ConformanceFallback` + `IsFastCharHeaderEligible`) to route straight to the target reader tier without redundant fallbacks or wasted transcoding.
  - Added strict leading UTF-8 BOM + `<?xml version="1.0" [encoding="utf-8"] [standalone="yes|no"]?>` + leading-whitespace handling directly in `FastXmlReader.SkipRootOpenTag()` (keeping real-world prolog payloads on Tier 1: **4.3×–14.4×** faster than `0.2.0`).
  - Extracted per-model `[MethodImpl(MethodImplOptions.NoInlining)]` read helpers (`__TryDeserializeModel_*`, `__TryDeserializeRoot_*`, `__xmlDcTryDeserializeModel_*`) in multi-model `XmlSerializerContext`s, eliminating multi-KB stack-frame zeroing and speeding up `GeneratedDefaultRead` by **-5.4% to -75.7%** vs. `0.2.0`.
  - Precomputed zero-boxing `uint` `XmlFastPathOptionFlags` in `XmlSerializerOptions.MakeReadOnly()`, enabled `WriteIndented = true` on unbounded `IBufferWriter<byte>` and `CoreXmlWriter` fast paths, wired `TrySerializeToCoreWriter` onto `XmlTypeInfo` overloads, and added bounded single-flush Tier-1 `TrySerializeToStream` support for writable non-`MemoryStream` streams (`FileStream`, `NetworkStream`, `BufferedStream`).

### Fixed
- Fixed concurrent first-use `DynamicMethod` compilation and cold plan-publication race in `ReflectionFastRead` / `ReflectionFastWrite` (`#1422`; PRs `#1425`–`#1426`).
- Added `RuntimeHelpers.TryEnsureSufficientExecutionStack()` recursion guards in `XmlSerializer.Read.cs` and stabilized cross-platform CI concurrency/PGO tests (`#1438`, `#1440`).
- Fixed `stx-workflow verify-packages` generated-context detection for Allman brace formatting (`#1439`).

### Changed
- **Source Generator & Internal Cleanup (PRs `#1395`–`#1403`, `#1428`–`#1436`):** Migrated `CoreXml.SourceGeneration` emitters onto `SourceWriter`/`BlockScope`, added `CoreXml.Libraries.slnx` and `LibrariesDebug`/`LibrariesRelease` solution configurations, removed unused `using` directives and redundant suppressions across the repo, and renamed internal reader classes (`XmlByteReader` → `Utf8CoreXmlReader`, `StandardXmlReader` → `Utf16ConformanceXmlReader`) with full tier-ladder documentation in `docs/ENGINEERING.md`.
- **Test Suite Modernization (`#1404`–`#1413`; PRs `#1414`–`#1421`, `#1423`–`#1424`):** Migrated all **58** test projects from xUnit/VSTest onto **NUnit 5 + Shouldly + native Microsoft.Testing.Platform (MTP)**, split monolithic `CoreXml.Tests` into 4 focused projects (`CoreXml.Tests`, `CoreXml.Serialization.Tests`, `CoreXml.SourceGeneration.Tests`, `CoreXml.Corpus.Tests`), and eliminated redundant BCL SHA-256 disk hashing and default PE-image disk writes.
- Added root `TRIBUTES.md` (repo-only, excluded from NuGet packages; PR `#1427`).

## [0.2.0] - 2026-12-25

Pre-1.0 `0.2.0` release of the `CoreXml` ecosystem (**52 `src/*` projects**, **51 packable NuGet packages**: 50 on `net10.0`, all 51 including `net11.0`-only `CoreXml.Compression` on `net11.0`). All shipped assemblies are strong-name signed (`PublicKeyToken=cb1b1974a756f606`) with zero `unsafe` blocks in `src/`.

### Security
- **Memory Safety, Zero-`unsafe` & Compile-Time Guardrails (`#1238`, `#1240`, `#1242`, `#1244`, `#1246`, `#1249`, `#1361`):**
  - Replaced `stackalloc` usages across `src/` with C# 12 `[InlineArray]` `ref struct` stack buffers (`StackBufferN<T>`), set `<AllowUnsafeBlocks>false</AllowUnsafeBlocks>` with MSBuild `VerifyNoUnsafeBlocksInSrc`, and added `BannedApiAnalyzers` (`RS0030`) blocking `Unsafe.*`, `GC.AllocateUninitializedArray`, `Marshal`/`GCHandle`/`NativeMemory`, unsafe `MemoryMarshal`/`CollectionsMarshal`, and `Vector*.*Unsafe`.
  - Defaulted `ArrayPool<T>` and `Utf8ByteArena` cleanup to zero buffers on return/disposal (`zeroBuffersOnDispose = true`) while removing redundant double-clearing before `ArrayPool<T>.Return`.
  - Added internal compile-time Roslyn analyzer `CoreXml.InternalAnalyzers` rules `CXMS001`–`CXMS004` enforcing `clearArray: true`, no `stackalloc`, non-constant-`false` `zeroBuffersOnDispose`, and explicit `TimeSpan` timeouts on `Regex` calls across all 52 `src/*` projects.
  - Added public security analyzers **`CXML1013`** (excessive/unbounded resource quotas) and **`CXML1014`** (disabled pooled buffer zeroing opt-out) to `CoreXml.Analyzers` (145 `CXML*` + 11 `CXMLG*` rules total).
- **4-Layer XML Attack-Surface, BCL CVE & Serializer Hardening (`#1251`–`#1345`):**
  - Hardened XInclude fallback depth, reader/DOM quotas, exponential retry backoff against quadratic incomplete-token rescanning (`XmlStreamingRetryState`), `xs:redefine` / unresolved `xs:include` / WSDL catalog fail-closed handling, ECMA-376 ZIP span disjointness and unprefixed attributes, XPath 2.0 multi-binding depth / local step caps / regex quantifier bounds, MTOM/Zstd/EPUB PI limits, and collapsed legacy CBC error paths.
  - Hardened `CoreXml.Cryptography`, `XAdES`, `Saml2`, `CoreWCF.Security`, and `As4` against historical .NET XML CVE classes with new opt-in/bounded controls: `MaxCandidateVerificationAttempts`, `MaxCertificatesPerEntity`, `MaxUnsignedProperties`, `VerifiedTargetXmlUtf8`, and `StripVerifiedSecurityHeader`, plus SVG `<use>` DAG, Catalogs privacy, TaxFiling/Schematron depth, and Zip disposal guards.
  - Hardened wire UTF-8/UTF-16/UTF-32 decoding, `U+FEFF`/multi-BOM parity, transport charset mismatches, XML 1.1 control-character rules, fragment/trivia escaping, QName patching, `z:Ref` allowlists, duplicate keys/elements, closed-generic NRT/`required`, cyclic record sets/dictionaries, canonical Base64, seeded CodeLists hashing, `PipeReader` cancellation, KML/GPX byte limits, OIM XML characters, and scalar bounds/scrubbing.
  - Hardened strict temporal, duration, calendar, and ISO 8601 parsing across core (`TimeOnly`, `DataContract` `DateTimeOffset`, `Utf8XmlReader`), protocols (`Saml2`, `CoreWCF.Security`, `Cryptography`, `XAdES`, `As4`, `ReliableMessaging`), validation (`Schema`, `RelaxNg`, `XPath2`), and vertical/media packages — rejecting out-of-range hours/minutes/seconds, trailing dots, and evergreen time-only timestamps instead of rolling over.
- **Fuzzing-Discovered Fix & Policy Alignment (`#1237`, `#1361`):**
  - Fixed `RelaxNgCompiler.RestrictionChecker.CollectReachable` so bare undefined compact-syntax define references throw `RelaxNgException` (`RelaxNgErrorCode.SchemaCompileError`) instead of raw `KeyNotFoundException`.
  - Synced `SECURITY.md` from `main` (`#1237`): MIT `"AS IS"` terms, no response SLA, explicit caller opt-in scope boundaries, and prohibition on PHI/PII/credentials in vulnerability reports.

### Added
- **Strong-Name Assembly Signing (`#1346`):** Generated a 2048-bit RSA key (`CoreXml.snk`, `PublicKeyToken=cb1b1974a756f606`), enabled `<SignAssembly>true</SignAssembly>` with MSBuild `VerifyStrongNameInSrc`, and updated `<InternalsVisibleTo>` to carry the public key across all 51 packable packages (`0` `CS8002` suppressions).
- **Shared Canonical Primitives (`#1360`):**
  - Added strict `XmlScalar.TryParseXsdDateTime` (UTF-8 & UTF-16, optional `requireTimezone`/`requireUtcZ`, XML 1.0 whitespace trimming, `0001..9999`, uppercase `'T'`/`'Z'`, `24:00:00(.0+)?` rollover, `±14:00`, `utcTicks` bounds) and refactored 9 companion packages onto it.
  - Promoted `CoreXml.Schema.XmlSchemaDuration` and unified `XmlStreamingRetryState` and `Utf8LineTracker` in `CoreXml.Internal`.
- **11-Target / 8-Corpus Fuzz Suite (`#1361`):** Expanded `tools/CoreXml.Fuzzing` with `serializer` (including source-generated `FuzzSerializerContext`), `schema`, `container`, and `encoding` targets, 4 new deterministic seed corpora (25 new `.bin` seeds), and permanent CI regressions in `tests/CoreXml.FuzzRegressions/V020SecurityAndFuzzRegressionTests.cs` (`1,200,175` executions, `0` findings after fix).
- **Buffer & Root-Override Overloads (`#1207`):** Added `XmlSerializer` `IBufferWriter<byte>`/`ReadOnlySpan<byte>` `XmlRootOverride` and `ReadOnlySequence<byte>` overloads.

### Performance
- **Expanded `.NET 10` & `.NET 11` Reflection and Source-Gen Fast Paths (`#1200`–`#1236`):** Accelerated DataContract reflection and async fast paths, prefixed reads/writes, hoisted `XmlSerializerOptions.Namespaces` prefixes, speculative + length-switch tag/attribute dispatch, fused UTF-8 text validation/entity decoding and UTF-16 ASCII narrowing/escaping, `PipeReader` small multi-segment coalescing, positional records, `init`-only/required members, fields, `XmlIgnoreCondition`/`EmitDefaultValue=false`, `ImmutableArray`/`HashSet`/`Collection` and interface collections, raw string-keyed BCL dictionaries, root scalars/collections, closed generics, single-concrete inheritance, `[Flags]`/wide enums, and 33 `FastScalarKind`s including `.NET 11` `BFloat16`/`Decimal32`/`Decimal64`/`Decimal128`.
- **Hot-Path Optimizations (`#1360`):** Removed intermediate string/byte[] allocation in `XadesXmlHelpers.SpliceBeforeRootClose`; added async `WriteAsync` overrides on `OverflowTrackingStream` in `CoreXml.CoreWCF` and `CoreXml.CoreWCF.Security`; added a bounded 64-entry `NonBacktracking` `Regex` cache in `CoreXml.S1000D/ApplicabilityEvaluator`; and switched `CoreXml.Xbrl/XdtDimensionValidator` to `FrozenSet<XmlExpandedName>.Empty`.

### Changed
- **Unshipped API Consolidation & Deduplication (`#1360`):** Made `CoreXml.Internal.StackBuffer2048<T>` `internal` and removed unused `this[int]` indexers from all 11 `StackBuffer4..4096<T>` types (all `0.1.0` shipped symbols preserved). Removed 4 duplicate retry/line-tracker files and 2 duplicate XSD duration structs across `CoreXml.Schema` and `CoreXml.RelaxNg`.

## [0.1.0] - 2026-12-22

Initial `0.1.0` release baseline of the `CoreXml` ecosystem (**52 `src/*` projects**, **51 packable NuGet packages**: 50 on `net10.0`, all 51 including `net11.0`-only `CoreXml.Compression` on `net11.0`).

### Changed
- Renamed the pre-1.0 ecosystem (zero shipped APIs) from `System.Text.Xml` / `System.Net.Http.Xml` to **`CoreXml`** / **`CoreXml.Http`** (packages, namespaces, solutions, `CoreXml*` public adapter types, `CXML*`/`CXMLG*`/`CXMLPQC001` diagnostic IDs, `CoreXml.*` analyzer categories, `CoreXml.Serialization.EnableReflectionContractDiscovery` feature switch, `CXML_*` runtime reason codes, and `ChaseDRedmon/CoreXml` repository links).

### Added
- **Core Serialization, UTF-8 Token APIs & Streaming I/O (`CoreXml`, `CoreXml.SourceGeneration`):**
  - Owned UTF-8/UTF-16 XML 1.0 (Fourth & Fifth Edition) and XML 1.1 / Namespaces 1.1 readers, writers, read-only `XmlDocument` DOM, mutable `XmlElementNode`, `xml:id`, `xml:base`, opt-in XInclude 1.0/1.1, opt-in `ExternalDtdResolver` with `XmlExternalDtdLimits`, and `AllowAdditionalEncodings` / `EncodingProvider`.
  - SIMD-accelerated `Utf8XmlReader` (`ref struct`, multi-segment, `FragmentMode`, attribute-dense fast paths, contiguous UTF-8 scalar parsing) and `Utf8XmlWriter` (`IBufferWriter<byte>`, `XmlEncodedText`, `WriteRawUtf8`), plus `XmlPooledBufferWriter`, `XmlPrefixedReadStream`, `XmlMultipartReader`, and `XmlScalar`/`XmlWhitespace`/`XmlEncoding` primitives.
  - Reflection and Roslyn source-generated (`[XmlSerializable]`, `XmlSerializerContext`, `CXMLG001`–`CXMLG011`) serialization with `DataContract` parity, C# 15 unions, polymorphism, `XmlReferenceHandler.Preserve`, `[XmlChoiceIdentifier]`, unwrapped repeated collections, typed mixed content, opt-in `IXmlSerializable`, and incremental `PipeReader`/`PipeWriter`/`IAsyncEnumerable<T>` streaming (including `0x1E` `FramedDocuments` and streaming MTOM/XOP).
- **`.NET 10` & `.NET 11` Multi-Targeting & Runtime Async:**
  - Dual-targets `net10.0` (SDK `10.0.405` / runtime `10.0.16`) and `net11.0` (SDK `11.0.101` / runtime `11.0.1`) with zero `#if NET*` blocks in `src/` (`.net10.cs`/`.net11.cs` suffix routing), centralized `runtime-async=on` on `net11.0`, `IsAotCompatible=true`, `PublicApiAnalyzers` baselines, SourceLink, and deterministic builds.
- **Roslyn Analyzers, Code Fixes & Migration Tooling (`CoreXml.Analyzers`):**
  - **143** `CXML*` Roslyn diagnostics (`CXML1001`–`CXML8203`, `CXML9001`–`CXML9009`), **11** `CXMLG*` generator diagnostics (`CXMLG001`–`CXMLG011`) — **154** rules total — and **86** automated IDE / `dotnet format` code fixes (`81 CXML*` + `5 CXMLG*`) covering all 51 packable packages.
  - Auto-bundled in `CoreXml.nupkg` and available standalone (`netstandard2.0`, zero runtime dependency) with `.editorconfig` migration and post-quantum governance presets.
- **Web, HTTP, SOAP, Compression & JSON Companions:**
  - `CoreXml.Http` (`XmlContent`, `HttpClient`/`HttpContent` streaming XML extensions, plus streaming MTOM/XOP and zero-spill multipart helpers: `MtomXmlContent`, `MtomPackageContent`, `HttpContentMtomExtensions`, `HttpClientMtomExtensions`), `CoreXml.AspNetCore` (`PipeReader`/`PipeWriter` MVC formatters), `CoreXml.CoreWCF` (SOAP 1.1/1.2, `DataContract`, streaming MTOM/XOP, WS-Addressing 1.0, typed SOAP faults), `CoreXml.Compression` (`net11.0` Zstandard pipe framing), `CoreXml.Json`, and `CoreXml.Json.AspNetCore` (FHIR R4 directory bridge).
- **XML Cryptography, Post-Quantum & Trust Packages:**
  - `CoreXml.Cryptography` (streaming Exc-C14N / C14N 1.0 / C14N 1.1, XPath Filter 2.0, XMLDSig 1.1, XML Encryption 1.1 AES-GCM/RSA-OAEP-SHA256/ECDH-ES, detached AEAD, and `[Experimental("CXMLPQC001")]` ML-DSA/ML-KEM profiles), quarantined opt-in `CoreXml.Cryptography.Legacy`, `CoreXml.CoreWCF.Security` (IHE XUA SAML 2.0, WS-Security 1.1.1, WS-Trust 1.3/1.4, SwA/MTOM), `CoreXml.Cryptography.XAdES`, `CoreXml.Packaging.Asic`, `CoreXml.Saml2`, `CoreXml.As4`, and `CoreXml.Iso20022`.
- **Query, Validation, Containers, Security & Industry Verticals:**
  - `XPath`, `XPath2` (with Schematron `xpath2`/`xpath3`), `Schema` (W3C XSD 1.0), `Schematron`, `RelaxNg` (XML/Compact + NVDL), `DtdInfoset`, `Packaging.Zip` (OPC/OCF/KMZ), `Svg.Sanitizer`, `Trivia` (lossless red/green tree & span patcher), `Catalogs`, `Linking` (XLink/XPointer), and 23 industry vertical packages (`Wsdl`, `ReliableMessaging`, `Xbrl`, `Fpml`, `EInvoicing`, `TaxFiling`, `LegalDocML`, `Niem`, `CodeLists`, `Epub`, `Publishing`, `S1000D`, `Manufacturing`, `Geospatial.{Gpx,Kml,Gml,Metadata}`, `Media.{TimedText,Dash,Imf,Broadcast}`, `BuildTools`, `Localization`). See [docs/PACKAGES.md](docs/PACKAGES.md) for the full catalog.
- **Verification, Benchmarks & Supply-Chain Hardening:**
  - W3C 20130923 XML conformance suite, `tests/CoreXml.BclParity.Tests`, SharpFuzz harness (`tools/CoreXml.Fuzzing`) + `tests/CoreXml.FuzzRegressions`, NativeAOT/trimmed `AotGate`, external 51-package consumer verification (`verify_packages.py`), and cross-language PubMed / Attribute-Heavy / TechEmpower / CoreWCF / companion benchmark suites (`CoreXml.Benchmarks.slnx`, [docs/BENCHMARKS.md](docs/BENCHMARKS.md)).
  - SHA-pinned GitHub Actions (including NuGet.org Trusted Publishing via `NuGet/login` and immutable draft-first GitHub Releases with `SHA256SUMS.txt` and build provenance attestations in `release.yml`), Central Package Management (`Directory.Packages.props`), NuGet `packages.lock.json` lockfiles, `NuGetAudit` (`all`/`low`), `dependency-submission.yml` snapshot workflow, Dependabot, cross-platform Windows/macOS CI sanity checks, `.gitattributes`, `CODE_OF_CONDUCT.md`, and shared NuGet `<PackageIcon>`.
