# CoreXml Roslyn Analyzers, Code Fixes & Migration Guide

`CoreXml` ships **147 Roslyn diagnostics (`CXML1001`–`CXML8203`, `CXML9001`–`CXML9009`, including security quota/zeroing rules `CXML1013`–`CXML1015` and `CXML6010`, `0.4.0` expanded `System.Xml`/`SignedXml` migration fixes `CXML3001`/`CXML3004`/`CXML3010`/`CXML3011`/`CXML6008` with multi-URI `FixAll`, and `CXML9001` implicit Stage-2 profile default warnings)**, **12 source generator diagnostics (`CXMLG001`–`CXMLG012`, including opt-in `CXMLG012` Tier-1 fast-path bailout reporting)**, and **87 automated IDE / `dotnet format` code fixes** (`82` for `CXML*` rules + `5` for `CXMLG001`–`CXMLG011`) covering the core and companion packages (**51 total packable packages** including standalone `CoreXml.Analyzers`) plus guided migration from legacy `System.Xml.*`, `DataContractSerializer`, `Microsoft.AspNetCore.Mvc.Formatters.Xml`, `Newtonsoft.Json`, `System.Security.Cryptography.Xml`, `System.IO.Packaging`, and stock CoreWCF. See [docs/MIGRATION.md](../MIGRATION.md) for side-by-side Before/After migration guides.

## Installation

### 1. Automatic (Bundled with `CoreXml`)

No extra package reference is required. `CoreXml.Analyzers.dll` and `CoreXml.CodeFixes.dll` are bundled under `analyzers/dotnet/cs/` inside the core `CoreXml` NuGet package and flow transitively to every companion runtime package built on `CoreXml` (all 48 companion runtime libraries).

### 2. Standalone Migration Audit (Zero Runtime Dependency)

To audit a legacy `System.Xml` codebase *before* adopting `CoreXml`, install the standalone development-dependency analyzer package:

```xml
<ItemGroup>
  <PackageReference Include="CoreXml.Analyzers" Version="0.4.0" PrivateAssets="all" />
</ItemGroup>
```

---

## `.editorconfig` Presets

### Preset A: Everyday Library Mode (Default)

Out of the box, correctness (`Usage`), `Security`, and critical `Performance` / `AOT` rules report as `warning`, while `Migration` and optional fast-path suggestions report as `suggestion` (`Info`) so existing code builds cleanly:

```ini
[*.cs]
# Default severities (explicitly shown for clarity)
dotnet_analyzer_diagnostic.category-CoreXml.Usage.severity = warning
dotnet_analyzer_diagnostic.category-CoreXml.Security.severity = warning
dotnet_analyzer_diagnostic.category-CoreXml.Migration.severity = suggestion
```

### Preset B: Strict `System.Xml` Migration Mode

Promote all `CoreXml.Migration` rules (`CXML3xxx`, `CXML4008`, `CXML4027`, `CXML4045`, `CXML5007`, `CXML5016`, `CXML6008`, `CXML6009`, `CXML7006`, `CXML7011`, `CXML7016`, `CXML8005`, `CXML8105`) to `warning` or `error` to systematically eliminate legacy `System.Xml` usage and prevent regressions in CI:

```ini
[*.cs]
# Use 'warning' or 'error' to prevent legacy System.Xml regressions in CI
dotnet_analyzer_diagnostic.category-CoreXml.Migration.severity = warning
```

### Preset C: NativeAOT & Trimming Enforcement

When `<PublishAot>true</PublishAot>` or `<PublishTrimmed>true</PublishTrimmed>` is set in your `.csproj`, `CXML2002`, `CXML4004`, `CXML4026`, `CXML4042`, `CXML4063`, and `CXML6005` automatically elevate from `Info` to `Warning`. To fail the build on any reflection fallback:

```ini
[*.cs]
dotnet_analyzer_diagnostic.category-CoreXml.AOT.severity = error
```

### Preset D: Post-Quantum & Strict Lifecycle Governance

Enable `CXML9008` (disabled by default) and elevate `CXML9004` to track legacy compatibility dependencies and guide active classical presets toward directional transition or post-quantum presets:

```ini
[*.cs]
dotnet_diagnostic.CXML9004.severity = warning
dotnet_diagnostic.CXML9008.severity = suggestion
```

### Excluding Intentional BCL Oracle Tests or Benchmarks

Projects that intentionally compare `CoreXml` against legacy `System.Xml` (such as parity tests or benchmarks) can silence migration suggestions in those directories only:

```ini
[{tests/*BclParity*,benchmarks}/**/*.cs]
dotnet_analyzer_diagnostic.category-CoreXml.Migration.severity = none
```

---

## Rule Index

### Core Correctness, Options, Lifetime & Security (`CoreXml`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML1001](CXML1001.md) | `CoreXml.Usage` | `Warning` | Yes | Invalid or mutually exclusive XML options configuration |
| [CXML1002](CXML1002.md) | `CoreXml.Usage` | `Warning` | — | Do not mutate frozen or in-use XmlSerializerOptions |
| [CXML1003](CXML1003.md) | `CoreXml.Usage` | `Warning` | — | Incompatible XmlSerializerOptions passed to async deserialization |
| [CXML1004](CXML1004.md) | `CoreXml.Security` | `Warning` | — | Review DTD or external resource processing opt-in |
| [CXML1005](CXML1005.md) | `CoreXml.Usage` | `Warning` | Yes | System.Xml.Serialization attribute is ignored by CoreXml |
| [CXML1006](CXML1006.md) | `CoreXml.Usage` | `Warning` | — | Invalid CoreXml serialization attribute or XML NCName |
| [CXML1007](CXML1007.md) | `CoreXml.Usage` | `Warning` | Yes | Dispose pooled or owned CoreXml resource |
| [CXML1008](CXML1008.md) | `CoreXml.Usage` | `Warning` | Yes | Do not escape XmlDocument view past using scope |
| [CXML1009](CXML1009.md) | `CoreXml.Usage` | `Warning` | Yes | Complete CoreXml streaming writer before disposing |
| [CXML1010](CXML1010.md) | `CoreXml.Usage` | `Warning` | Yes | Unsafe Utf8XmlReader span access on segmented or escaped input |
| [CXML1011](CXML1011.md) | `CoreXml.Usage` | `Warning` | — | Do not enumerate DeserializeAsyncEnumerable more than once |
| [CXML1012](CXML1012.md) | `CoreXml.AOT` | `Warning` | Yes | Use XmlSerializableConverterFactory.CreateAotSafe in AOT or trimmed projects |
| [CXML1013](CXML1013.md) | `CoreXml.Security` | `Warning` | — | Review unbounded or excessive CoreXml resource quota |
| [CXML1014](CXML1014.md) | `CoreXml.Security` | `Warning` | — | Review disabled pooled buffer zeroing opt-out |
| [CXML1015](CXML1015.md) | `CoreXml.Security` | `Info` | — | Caller-owned buffer, stream, or pipe is not automatically zeroed by CoreXml |

### Core Performance, UTF-8 Fast Paths & NativeAOT (`CoreXml`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML2001](CXML2001.md) | `CoreXml.Performance` | `Warning` | Yes | Cache and reuse XmlSerializerOptions instances |
| [CXML2002](CXML2002.md) | `CoreXml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload over reflection serialization |
| [CXML2003](CXML2003.md) | `CoreXml.AOT` | `Warning` | Yes | Pass XmlSerializerContext directly instead of wrapping in XmlSerializerOptions.TypeInfoResolver |
| [CXML2004](CXML2004.md) | `CoreXml.Performance` | `Info` | Yes | Use XmlSerializer.SerializeToUtf8Bytes instead of Encoding.UTF8.GetBytes |
| [CXML2005](CXML2005.md) | `CoreXml.Performance` | `Info` | Yes | Parse or deserialize UTF-8 bytes directly instead of decoding to string first |
| [CXML2006](CXML2006.md) | `CoreXml.Performance` | `Info` | Yes | Use allocation-free UTF-8 equality helpers instead of string properties |
| [CXML2007](CXML2007.md) | `CoreXml.Performance` | `Info` | Yes | Avoid repeated UTF-16 string tag encoding in Utf8XmlWriter loops |
| [CXML2008](CXML2008.md) | `CoreXml.Performance` | `Info` | — | Reuse Utf8XmlWriter or Utf8XmlStreamWriter across loop iterations via Reset |
| [CXML2009](CXML2009.md) | `CoreXml.Performance` | `Info` | — | Consider pooled read-only Dom.XmlDocument.Parse when tree is never mutated |
| [CXML2010](CXML2010.md) | `CoreXml.Performance` | `Info` | Yes | Prefer HttpRequest.BodyReader or HttpResponse.BodyWriter pipes over Body streams |

### Source Generator Companion Rules (`CoreXml.SourceGeneration`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML2050](CXML2050.md) | `CoreXml.Usage` | `Warning` | Yes | Type passed to XmlSerializerContext is not registered via [XmlSerializable] |
| [CXML2051](CXML2051.md) | `CoreXml.Performance` | `Warning` | Yes | XmlSourceGenerationMode.Metadata disables generated fast serialization handlers |
| [CXML2052](CXML2052.md) | `CoreXml.Usage` | `Warning` | — | XmlSourceGenerationOptions applied without any [XmlSerializable] registrations |
| [CXML2053](CXML2053.md) | `CoreXml.Usage` | `Warning` | Yes | PreserveObjectReferences requires UseDataContractAttributes = true |
| [CXML2054](CXML2054.md) | `CoreXml.Usage` | `Warning` | — | XmlSerializerContext has no generated Default property; reference CoreXml.SourceGeneration |
| [CXML2055](CXML2055.md) | `CoreXml.Performance` | `Warning` | — | Defining System.Globalization.CultureInfo disables generated fast-write handlers |

### Core BCL `System.Xml` & `DataContractSerializer` Migration

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML3001](CXML3001.md) | `CoreXml.Migration` | `Info` | Yes | Migrate System.Xml.Serialization.XmlSerializer to CoreXml.XmlSerializer |
| [CXML3002](CXML3002.md) | `CoreXml.Migration` | `Info` | Yes | Migrate System.Xml.Serialization attribute to CoreXml.Serialization |
| [CXML3003](CXML3003.md) | `CoreXml.Migration` | `Info` | — | Migrate XmlAttributeOverrides to IXmlTypeInfoResolver.WithAddedModifier or XmlRootOverride |
| [CXML3004](CXML3004.md) | `CoreXml.Migration` | `Info` | Yes | Migrate DataContractSerializer to CoreXml with DataContractXmlTypeInfoResolver |
| [CXML3005](CXML3005.md) | `CoreXml.Migration` | `Info` | — | Register IXmlSerializable types with XmlSerializableConverterFactory for CoreXml |
| [CXML3006](CXML3006.md) | `CoreXml.Migration` | `Info` | Yes | Migrate System.Xml.Serialization.XmlSerializerNamespaces to CoreXml.Serialization |
| [CXML3010](CXML3010.md) | `CoreXml.Migration` | `Info` | Yes | Migrate System.Xml.Linq types to CoreXml.Nodes or Dom.XmlDocument |
| [CXML3011](CXML3011.md) | `CoreXml.Migration` | `Info` | Yes | Migrate System.Xml.XmlDocument to Dom.XmlDocument or Nodes.XmlDocumentNode |
| [CXML3012](CXML3012.md) | `CoreXml.Migration` | `Info` | — | Migrate System.Xml.XmlReader to Utf8XmlReader or CoreXmlReader |
| [CXML3013](CXML3013.md) | `CoreXml.Migration` | `Info` | — | Migrate System.Xml.XmlWriter to Utf8XmlWriter or Utf8XmlStreamWriter |
| [CXML3014](CXML3014.md) | `CoreXml.Migration` | `Info` | — | Migrate XmlSerializerAssembly or sgen to CoreXml.SourceGeneration |

### HTTP Streaming XML (`CoreXml.Http`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML4001](CXML4001.md) | `CoreXml.Performance` | `Info` | Yes | Use PostAsXmlAsync/PutAsXmlAsync/PatchAsXmlAsync or XmlContent.Create instead of StringContent |
| [CXML4002](CXML4002.md) | `CoreXml.Performance` | `Info` | Yes | Use streaming ReadFromXmlAsync or GetFromXmlAsync instead of buffering string or byte[] |
| [CXML4003](CXML4003.md) | `CoreXml.Performance` | `Info` | — | Consider GetFromXmlAsAsyncEnumerable for streaming XML collection enumeration |
| [CXML4004](CXML4004.md) | `CoreXml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload on HTTP XML extension methods and XmlContent.Create |
| [CXML4005](CXML4005.md) | `CoreXml.Usage` | `Warning` | Yes | Type passed to HTTP XML helper is not registered on XmlSerializerContext |
| [CXML4006](CXML4006.md) | `CoreXml.Usage` | `Warning` | Yes | Dispose HttpResponseMessage or standalone XmlContent |
| [CXML4007](CXML4007.md) | `CoreXml.Usage` | `Info` | Yes | Forward CancellationToken to HTTP XML helper method |
| [CXML4008](CXML4008.md) | `CoreXml.Migration` | `Info` | Yes | Migrate manual HttpClient + System.Xml.Serialization.XmlSerializer to CoreXml.Http |

### ASP.NET Core MVC Formatters (`CoreXml.AspNetCore`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML4020](CXML4020.md) | `CoreXml.AOT` | `Warning` | Yes | Pass XmlSerializerContext directly instead of wrapping in CoreXmlOptions |
| [CXML4021](CXML4021.md) | `CoreXml.Usage` | `Warning` | Yes | Do not register both BCL XML formatters and CoreXml formatters |
| [CXML4022](CXML4022.md) | `CoreXml.Usage` | `Warning` | — | Do not mutate XmlSerializerOptions after passing to CoreXml.AspNetCore |
| [CXML4023](CXML4023.md) | `CoreXml.Usage` | `Warning` | — | Incompatible XmlSerializerOptions passed to CoreXml.AspNetCore formatter |
| [CXML4024](CXML4024.md) | `CoreXml.Performance` | `Info` | — | Avoid enabling AllowSynchronousIO when using CoreXml.AspNetCore |
| [CXML4025](CXML4025.md) | `CoreXml.Usage` | `Warning` | — | Invalid or reserved XML key written to ProblemDetails.Extensions |
| [CXML4026](CXML4026.md) | `CoreXml.AOT` | `Info` (`Warning` under AOT) | Yes | Use XmlSerializerContext and register [FromBody] models in CoreXml.AspNetCore |
| [CXML4027](CXML4027.md) | `CoreXml.Migration` | `Info` | Yes | Migrate Microsoft.AspNetCore.Mvc.Formatters.Xml to CoreXml.AspNetCore |

### XML↔JSON & FHIR R4 Transcoding (`CoreXml.Json` & `.AspNetCore`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML4040](CXML4040.md) | `CoreXml.Performance` | `Warning` | Yes | Cache and reuse XmlJsonTranscoder and FhirDirectoryBridge instances |
| [CXML4041](CXML4041.md) | `CoreXml.Usage` | `Warning` | — | Invalid XmlJsonTranscodeOptions configuration |
| [CXML4042](CXML4042.md) | `CoreXml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlJsonTranscoder.FromContext over FromOptions when XmlSerializerContext is available |
| [CXML4043](CXML4043.md) | `CoreXml.Usage` | `Warning` | Yes | Unsupported or incomplete model configuration for XmlJsonTranscoder |
| [CXML4044](CXML4044.md) | `CoreXml.Performance` | `Info` | — | Consider streaming XmlJsonTranscoder instead of deserializing and re-serializing POCO |
| [CXML4045](CXML4045.md) | `CoreXml.Migration` | `Info` | — | Migrate Newtonsoft.Json XML/JSON conversion to streaming CoreXml.Json |

### Zstandard Streaming Compression (`CoreXml.Compression`, `net11.0`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML4060](CXML4060.md) | `CoreXml.Security` | `Warning` | Yes | Specify a finite maxDecompressedBytes limit on ZstandardPipeReader |
| [CXML4061](CXML4061.md) | `CoreXml.Usage` | `Warning` | Yes | Dispose ZstandardPipeReader, ZstandardPipeWriter, or ZstdXmlDirectory resource properly |
| [CXML4062](CXML4062.md) | `CoreXml.Usage` | `Warning` | Yes | Complete ZstandardPipeWriter before disposing after direct XmlSerializer.SerializeAsync |
| [CXML4063](CXML4063.md) | `CoreXml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload on ZstandardPipeWriter.SerializeAsync |
| [CXML4064](CXML4064.md) | `CoreXml.Usage` | `Warning` | — | Check the boolean return value of ZstdXmlDirectoryStore.TryWriteHttpAsync |
| [CXML4065](CXML4065.md) | `CoreXml.Security` | `Warning` | — | Review ZstdXmlDictionary HTTP negotiation and RFC 9842 authorization requirements |
| [CXML4066](CXML4066.md) | `CoreXml.Performance` | `Warning` | — | Build ZstdXmlDirectoryBuilder off the ASP.NET Core request path |

### CoreWCF SOAP 1.1/1.2 & MTOM (`CoreXml.CoreWCF`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML5001](CXML5001.md) | `CoreXml.Usage` | `Warning` | — | UseCoreXml is not supported with RPC, SOAP-encoded, or MessageVersion.None contracts |
| [CXML5002](CXML5002.md) | `CoreXml.Usage` | `Warning` | — | Invalid SerializerContextType passed to UseCoreXml |
| [CXML5003](CXML5003.md) | `CoreXml.Usage` | `Warning` | — | Unsupported operation signature or MessageContract shape for UseCoreXml |
| [CXML5004](CXML5004.md) | `CoreXml.Usage` | `Warning` | Yes | Invalid PreserveObjectReferences or missing OperationContract with UseCoreXml |
| [CXML5005](CXML5005.md) | `CoreXml.Usage` | `Warning` | — | Potential WSDL-to-wire attribute drift on XmlSerializerFormat DTO |
| [CXML5006](CXML5006.md) | `CoreXml.Performance` | `Info` | Yes | Pass XmlSerializerContext type or enable FormatFaults on UseCoreXml |
| [CXML5007](CXML5007.md) | `CoreXml.Migration` | `Info` | Yes | Migrate stock CoreWCF XML, MTOM, fault, or WS-Addressing usage to CoreXml.CoreWCF |

### CoreWCF SOAP Security, WS-Security & IHE XUA (`CoreXml.CoreWCF.Security`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML5010](CXML5010.md) | `CoreXml.Security` | `Warning` | Yes | Register CoreXml.CoreWCF.Security middleware before UseServiceModel |
| [CXML5011](CXML5011.md) | `CoreXml.Security` | `Warning` | Yes | Dispose ValidatedSoapEnvelope, ValidatedSoapAttachmentPackage, or VerifiedSoapAttachment |
| [CXML5012](CXML5012.md) | `CoreXml.Usage` | `Warning` | Yes | Invalid or incomplete CoreXml.CoreWCF.Security configuration |
| [CXML5013](CXML5013.md) | `CoreXml.Security` | `Warning` | — | Configure a shared ReplayCache for SOAP security validation options |
| [CXML5014](CXML5014.md) | `CoreXml.Security` | `Warning` | — | Review SOAP security trust policy and body-protection scope |
| [CXML5015](CXML5015.md) | `CoreXml.Security` | `Info` | — | Use WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8 instead of reparsing with DOM |
| [CXML5016](CXML5016.md) | `CoreXml.Migration` | `Info` | — | Migrate stock CoreWCF message security or manual SAML validation to CoreXml.CoreWCF.Security |

### XML Cryptography & `SignedXml` Migration (`CoreXml.Cryptography`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML6001](CXML6001.md) | `CoreXml.Security` | `Warning` | Yes | Dispose CoreXml.Cryptography verified/decrypted result or admission resource |
| [CXML6002](CXML6002.md) | `CoreXml.Security` | `Warning` | — | Consume VerifiedXmlSelection or DecryptedXmlResult instead of original untrusted XML bytes |
| [CXML6003](CXML6003.md) | `CoreXml.Security` | `Warning` | — | Review weakened XML cryptography trust policy, key fallback, or broad WholeDocument selector |
| [CXML6004](CXML6004.md) | `CoreXml.Usage` | `Warning` | Yes | Invalid CoreXml.Cryptography profile, selector, ID rule, limits, or key ownership |
| [CXML6005](CXML6005.md) | `CoreXml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload on CoreXml.Cryptography serialization APIs |
| [CXML6006](CXML6006.md) | `CoreXml.Performance` | `Warning` | Yes | Use streaming ComputeDigest instead of CanonicalizeToUtf8Bytes or ApplyToUtf8Bytes plus HashData |
| [CXML6007](CXML6007.md) | `CoreXml.Performance` | `Info` | Yes | Prefer async streaming, fused serialize+sign/encrypt, or precompiled XPath filters |
| [CXML6008](CXML6008.md) | `CoreXml.Migration` | `Info` | Yes | Migrate XmlDsigExcC14NTransform or legacy algorithm URIs to CoreXml.Cryptography |
| [CXML6009](CXML6009.md) | `CoreXml.Migration` | `Info` | — | Migrate SignedXml, EncryptedXml, or XmlDsigXPathTransform to CoreXml.Cryptography |
| [CXML6010](CXML6010.md) | `CoreXml.Security` | `Warning` | — | Cryptographic or security plaintext materialized into unzeroed caller-owned buffer |

### XPath 1.0, XSD 1.0 & ISO Schematron (`XPath`, `Schema`, `Schematron`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML7001](CXML7001.md) | `CoreXml.Usage` | `Warning` | Yes | Invalid XmlNamespaceContext mutation, reserved prefix, or XPath budget/options |
| [CXML7002](CXML7002.md) | `CoreXml.Usage` | `Warning` | — | Invalid XPath 1.0 syntax, undeclared namespace prefix, or scalar AsNodeSet misuse |
| [CXML7003](CXML7003.md) | `CoreXml.Usage` | `Warning` | — | Do not escape XmlXPathDocument or XmlXPathNode past using Dom.XmlDocument scope |
| [CXML7004](CXML7004.md) | `CoreXml.Performance` | `Warning` | Yes | Cache compiled XmlXPathExpression or reuse XmlXPathDocument across queries |
| [CXML7005](CXML7005.md) | `CoreXml.Performance` | `Info` | Yes | Use typed EvaluateString/Boolean/Number/NodeSet or SelectSingleNode instead of intermediate wrappers |
| [CXML7006](CXML7006.md) | `CoreXml.Migration` | `Info` | Yes | Migrate System.Xml.XPath to CoreXml.XPath |
| [CXML7007](CXML7007.md) | `CoreXml.Usage` | `Warning` | Yes | Check XmlSchemaValidationResult.IsValid and use valid schema set/options |
| [CXML7008](CXML7008.md) | `CoreXml.Security` | `Warning` | — | Review disabled XSD validation checks or unvalidated IXmlSchemaResolver I/O |
| [CXML7009](CXML7009.md) | `CoreXml.Performance` | `Warning` | Yes | Cache compiled XmlCompiledSchema and avoid per-call default XmlSchemaValidationOptions |
| [CXML7010](CXML7010.md) | `CoreXml.Performance` | `Info` | Yes | Pass UTF-8 bytes directly or use ValidateAsync inside async methods |
| [CXML7011](CXML7011.md) | `CoreXml.Migration` | `Info` | Yes | Migrate System.Xml.Schema validation to CoreXml.Schema.XmlCompiledSchema |
| [CXML7013](CXML7013.md) | `CoreXml.Usage` | `Warning` | Yes | Check SchematronReport.IsValid, inspect Truncated, and use valid Schematron options |
| [CXML7014](CXML7014.md) | `CoreXml.Security` | `Warning` | Yes | Review unvalidated ISchematronIncludeResolver I/O or forward CancellationToken |
| [CXML7015](CXML7015.md) | `CoreXml.Performance` | `Warning` | Yes | Cache compiled SchematronSchema and reuse Dom.XmlDocument across validations |
| [CXML7016](CXML7016.md) | `CoreXml.Migration` | `Info` | — | Migrate XslCompiledTransform-based Schematron to native CoreXml.Schematron |

### XPath 2.0, RELAX NG & NVDL (`CoreXml.XPath2`, `CoreXml.RelaxNg`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML7020](CXML7020.md) | `CoreXml.Performance` | `Warning` | Yes | Cache compiled XmlXPath2Expression instead of recompiling or calling extension helpers inside loops |
| [CXML7021](CXML7021.md) | `CoreXml.Performance` | `Info` | Yes | Prefer typed EvaluateBoolean/Decimal/Double/String/Nodes over Evaluate(...).EffectiveBooleanValue() or AsNodes() |
| [CXML7022](CXML7022.md) | `CoreXml.Security` | `Warning` | — | Review unsafe RegexMatchTimeout or unjailed XPath 2.0 / RELAX NG resolver I/O |
| [CXML7023](CXML7023.md) | `CoreXml.Usage` | `Warning` | Yes | Check RelaxNgValidationResult.IsValid or NvdlValidationResult.IsValid and inspect Truncated |
| [CXML7024](CXML7024.md) | `CoreXml.Performance` | `Warning` | Yes | Cache compiled RelaxNgSchema/NvdlSchema and prefer UTF-8 spans or ValidateAsync in async methods |

### ZIP & ECMA-376 OPC Packaging (`CoreXml.Packaging.Zip`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML8001](CXML8001.md) | `CoreXml.Security` | `Warning` | — | Review dangerous ZIP/OPC security opt-ins and unbounded zip-bomb limits |
| [CXML8002](CXML8002.md) | `CoreXml.Usage` | `Warning` | — | Invalid stored-first entry ordering or overlapping part stream/writer on ZIP/OPC writer |
| [CXML8003](CXML8003.md) | `CoreXml.Usage` | `Warning` | Yes | Call Finish() on ZIP/OPC writer or use await using and CompleteAsync() for async XmlZipXmlPartWriter |
| [CXML8004](CXML8004.md) | `CoreXml.Performance` | `Info` | Yes | Prefer streaming OpenPartXmlReader/OpenPartXmlWriter over full-part buffering or UTF-16 decoding |
| [CXML8005](CXML8005.md) | `CoreXml.Migration` | `Info` | — | Migrate System.IO.Packaging.Package or ZipArchive with XML APIs to CoreXml.Packaging.Zip |

### SVG Sanitizer, Trivia & Localization (`Svg.Sanitizer`, `Trivia`, `Localization`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML8010](CXML8010.md) | `CoreXml.Security` | `Warning` | — | Weakened SvgSanitizerOptions policy or high-risk SVG allowlist entry |
| [CXML8011](CXML8011.md) | `CoreXml.Performance` | `Warning` | Yes | Cache SvgSanitizer instance and avoid UTF-8 string decode before Sanitize |
| [CXML8020](CXML8020.md) | `CoreXml.Security` | `Warning` | Yes | Avoid raw XML injection or disabled escaping in patcher and localization APIs |
| [CXML8021](CXML8021.md) | `CoreXml.Usage` | `Warning` | — | Emit output from XmlSpanPatcher instead of original XmlTriviaDocument or discarding edits |
| [CXML8022](CXML8022.md) | `CoreXml.Performance` | `Info` | Yes | Pass UTF-8 bytes directly to XmlTriviaDocument.Parse and use UTF-8 GetAttribute in loops |

### Catalogs, Linking & DTD Infoset (`Catalogs`, `Linking`, `DtdInfoset`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML8030](CXML8030.md) | `CoreXml.Security` | `Warning` | — | Review unsafe SSRF, DTD, or path-disclosure opt-in in Catalogs, Linking, or DtdInfoset |
| [CXML8031](CXML8031.md) | `CoreXml.Security` | `Warning` | — | Fail-closed XML catalog resolution bypass |
| [CXML8032](CXML8032.md) | `CoreXml.Performance` | `Warning` | Yes | Cache XmlCatalog, parse XLinkGraph from UTF-8 bytes, and avoid UTF-8 string decoding |

### Trust, Verification Ordering & Regulated Messaging (`XAdES`, `ASiC`, `SAML 2.0`, `AS4`, `ISO 20022`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML8100](CXML8100.md) | `CoreXml.Security` | `Warning` | — | Do not call XadesTimestampCodec.CreateSyntheticTimestampToken outside test projects |
| [CXML8101](CXML8101.md) | `CoreXml.Security` | `Warning` | — | Incomplete XAdES/ASiC configuration, verification order, or ignored IsValid |
| [CXML8102](CXML8102.md) | `CoreXml.Security` | `Warning` | — | Weakened SAML 2.0 verification or unverified metadata parsing |
| [CXML8103](CXML8103.md) | `CoreXml.Security` | `Warning` | — | Weakened AS4 / ebMS 3.0 replay cache, P-Mode, or GZip decompression limits |
| [CXML8104](CXML8104.md) | `CoreXml.Security` | `Warning` | — | Ignored ISO 20022 LAU/validation result or disabled envelope compliance check |
| [CXML8105](CXML8105.md) | `CoreXml.Migration` | `Info` | — | Migrate manual SignedXml or Microsoft.IdentityModel.Tokens.Saml2 code to CoreXml.Saml2 or XAdES |

### Industry Vertical Companion Packages (`Wsdl`, `ReliableMessaging`, `Xbrl`, `Fpml`, `EInvoicing`, `TaxFiling`, `LegalDocML`, `Niem`, `CodeLists`, `Epub`, `Publishing`, `S1000D`, `Manufacturing`, `Geospatial.*`, `Media.*`, `BuildTools`, `Localization`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML8200](CXML8200.md) | `CoreXml.Usage` | `Warning` | Yes | Check vertical validation, delivery, and path-containment results |
| [CXML8201](CXML8201.md) | `CoreXml.Security` | `Warning` | — | Review weakened vertical security, DTD, network, privacy, or compliance opt-ins |
| [CXML8202](CXML8202.md) | `CoreXml.Security` | `Warning` | — | Validate build-file paths with BuildPathContainmentPolicy |
| [CXML8203](CXML8203.md) | `CoreXml.Performance` | `Warning` | Yes | Cache compiled vertical assets and prefer UTF-8 fast paths |

### Cryptographic Lifecycle & Deprecation Governance (`CoreXml.Cryptography`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [CXML9001](CXML9001.md) | `CoreXml.Security` | `Warning` | Yes | Deprecated Stage-2 XML security profile preset; migrate to strict classical replacement |
| [CXML9002](CXML9002.md) | `CoreXml.Security` | `Warning` | Yes | Classical RSA or elliptic-curve key below strict classical floor (RSA-3072 / P-384) |
| [CXML9003](CXML9003.md) | `CoreXml.Security` | `Warning` | Yes | Deprecated or weak classical XML cryptographic algorithm enum usage |
| [CXML9004](CXML9004.md) | `CoreXml.Security` | `Info` | — | Dependency on CoreXml.Cryptography.Legacy or LegacyCompat security tier API |
| [CXML9005](CXML9005.md) | `CoreXml.Security` | `Info` | Yes | Prefer RSA-PSS or ECDSA P-384+ over RSASSA-PKCS1-v1_5 signature algorithms |
| [CXML9006](CXML9006.md) | `CoreXml.Security` | `Warning` | — | Unauthenticated legacy AES-CBC encryption used without outer-signature guard |
| [CXML9007](CXML9007.md) | `CoreXml.Security` | `Warning` | Yes | Deprecated legacy cryptography API scheduled for removal from Legacy |
| [CXML9008](CXML9008.md) | `CoreXml.Security` | `Disabled` | — | Post-quantum or transition preset available for active classical preset |
| [CXML9009](CXML9009.md) | `CoreXml.Security` | `Warning` | — | Evicted legacy algorithm URI passed outside CoreXml.Cryptography.Legacy |

### Source Generator Diagnostics (`CXMLG001`–`CXMLG012`)

Emitted by `CoreXml.SourceGeneration`, with IDE code fixes provided by `CoreXml.CodeFixes`:

| Rule ID | Summary | Code Fix |
| --- | --- | --- |
| `CXMLG001` | Invalid `[XmlSerializable]` context declaration | Yes (adds `partial` modifier / fixes context shape) |
| `CXMLG002` | Unsupported model for source generation | No (guidance in generator diagnostic) |
| `CXMLG003` | Invalid generated metadata member | Yes (fixes member declaration) |
| `CXMLG004` | Invalid `XmlSourceGenerationMode` | Yes (rewrites to valid mode) |
| `CXMLG005` | Invalid generated runtime setting | Yes (fixes incompatible option) |
| `CXMLG006` | Ambiguous XML union contract | No (requires disambiguating union cases) |
| `CXMLG007` | Invalid closed-hierarchy polymorphism | No (requires fixing derived hierarchy) |
| `CXMLG008` | Redundant closed-hierarchy inference | Yes (removes redundant attribute/flag) |
| `CXMLG009` | Invalid open generic derived type | No (requires closing/constraining generic type) |
| `CXMLG010` | Invalid `[XmlEnum]` wire name | No (requires valid XML enum value) |
| `CXMLG011` | Ambiguous or invalid `[XmlChoiceIdentifier]` contract | No (requires aligning choice enum & elements) |
| [CXMLG012](CXMLG012.md) | Opt-in (`Disabled` by default): `[XmlSerializable]` type in `Default` mode falls back from generated Tier-1 fast path | No (opt-in diagnostic naming exact disqualifier) |
