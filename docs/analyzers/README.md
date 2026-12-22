# System.Text.Xml Roslyn Analyzers, Code Fixes & Migration Guide

`System.Text.Xml` ships **143 Roslyn diagnostics (`STX1001`–`STX8203`, `STX9001`–`STX9009`)**, **11 source generator diagnostics (`STXG001`–`STXG011`)**, and **86 automated IDE / `dotnet format` code fixes** (`81` for `STX*` rules + `5` for `STXG001`–`STXG011`) covering the core and companion packages (**51 total packable packages** including standalone `System.Text.Xml.Analyzers`) plus guided migration from legacy `System.Xml.*`, `DataContractSerializer`, `Microsoft.AspNetCore.Mvc.Formatters.Xml`, `Newtonsoft.Json`, `System.Security.Cryptography.Xml`, `System.IO.Packaging`, and stock CoreWCF.

## Installation

### 1. Automatic (Bundled with `System.Text.Xml`)

No extra package reference is required. `System.Text.Xml.Analyzers.dll` and `System.Text.Xml.CodeFixes.dll` are bundled under `analyzers/dotnet/cs/` inside the core `System.Text.Xml` NuGet package and flow transitively to every companion runtime package built on `System.Text.Xml` (all 48 companion runtime libraries).

### 2. Standalone Migration Audit (Zero Runtime Dependency)

To audit a legacy `System.Xml` codebase *before* adopting `System.Text.Xml`, install the standalone development-dependency analyzer package:

```xml
<ItemGroup>
  <PackageReference Include="System.Text.Xml.Analyzers" Version="0.1.0-preview.1" PrivateAssets="all" />
</ItemGroup>
```

---

## `.editorconfig` Presets

### Preset A: Everyday Library Mode (Default)

Out of the box, correctness (`Usage`), `Security`, and critical `Performance` / `AOT` rules report as `warning`, while `Migration` and optional fast-path suggestions report as `suggestion` (`Info`) so existing code builds cleanly:

```ini
[*.cs]
# Default severities (explicitly shown for clarity)
dotnet_analyzer_diagnostic.category-System.Text.Xml.Usage.severity = warning
dotnet_analyzer_diagnostic.category-System.Text.Xml.Security.severity = warning
dotnet_analyzer_diagnostic.category-System.Text.Xml.Migration.severity = suggestion
```

### Preset B: Strict `System.Xml` Migration Mode

Promote all `System.Text.Xml.Migration` rules (`STX3xxx`, `STX4008`, `STX4027`, `STX4045`, `STX5007`, `STX5016`, `STX6008`, `STX6009`, `STX7006`, `STX7011`, `STX7016`, `STX8005`, `STX8105`) to `warning` or `error` to systematically eliminate legacy `System.Xml` usage and prevent regressions in CI:

```ini
[*.cs]
# Use 'warning' or 'error' to prevent legacy System.Xml regressions in CI
dotnet_analyzer_diagnostic.category-System.Text.Xml.Migration.severity = warning
```

### Preset C: NativeAOT & Trimming Enforcement

When `<PublishAot>true</PublishAot>` or `<PublishTrimmed>true</PublishTrimmed>` is set in your `.csproj`, `STX2002`, `STX4004`, `STX4026`, `STX4042`, `STX4063`, and `STX6005` automatically elevate from `Info` to `Warning`. To fail the build on any reflection fallback:

```ini
[*.cs]
dotnet_analyzer_diagnostic.category-System.Text.Xml.AOT.severity = error
```

### Preset D: Post-Quantum & Strict Lifecycle Governance

Enable `STX9008` (disabled by default) and elevate `STX9004` to track legacy compatibility dependencies and guide active classical presets toward directional transition or post-quantum presets:

```ini
[*.cs]
dotnet_diagnostic.STX9004.severity = warning
dotnet_diagnostic.STX9008.severity = suggestion
```

### Excluding Intentional BCL Oracle Tests or Benchmarks

Projects that intentionally compare `System.Text.Xml` against legacy `System.Xml` (such as parity tests or benchmarks) can silence migration suggestions in those directories only:

```ini
[{tests/*BclParity*,benchmarks}/**/*.cs]
dotnet_analyzer_diagnostic.category-System.Text.Xml.Migration.severity = none
```

---

## Rule Index

### Core Correctness, Options, Lifetime & Security (`System.Text.Xml`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX1001](STX1001.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Invalid or mutually exclusive XML options configuration |
| [STX1002](STX1002.md) | `System.Text.Xml.Usage` | `Warning` | — | Do not mutate frozen or in-use XmlSerializerOptions |
| [STX1003](STX1003.md) | `System.Text.Xml.Usage` | `Warning` | — | Incompatible XmlSerializerOptions passed to async deserialization |
| [STX1004](STX1004.md) | `System.Text.Xml.Security` | `Warning` | — | Review DTD or external resource processing opt-in |
| [STX1005](STX1005.md) | `System.Text.Xml.Usage` | `Warning` | Yes | System.Xml.Serialization attribute is ignored by System.Text.Xml |
| [STX1006](STX1006.md) | `System.Text.Xml.Usage` | `Warning` | — | Invalid System.Text.Xml serialization attribute or XML NCName |
| [STX1007](STX1007.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Dispose pooled or owned System.Text.Xml resource |
| [STX1008](STX1008.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Do not escape XmlDocument view past using scope |
| [STX1009](STX1009.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Complete System.Text.Xml streaming writer before disposing |
| [STX1010](STX1010.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Unsafe Utf8XmlReader span access on segmented or escaped input |
| [STX1011](STX1011.md) | `System.Text.Xml.Usage` | `Warning` | — | Do not enumerate DeserializeAsyncEnumerable more than once |
| [STX1012](STX1012.md) | `System.Text.Xml.AOT` | `Warning` | Yes | Use XmlSerializableConverterFactory.CreateAotSafe in AOT or trimmed projects |

### Core Performance, UTF-8 Fast Paths & NativeAOT (`System.Text.Xml`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX2001](STX2001.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache and reuse XmlSerializerOptions instances |
| [STX2002](STX2002.md) | `System.Text.Xml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload over reflection serialization |
| [STX2003](STX2003.md) | `System.Text.Xml.AOT` | `Warning` | Yes | Pass XmlSerializerContext directly instead of wrapping in XmlSerializerOptions.TypeInfoResolver |
| [STX2004](STX2004.md) | `System.Text.Xml.Performance` | `Info` | Yes | Use XmlSerializer.SerializeToUtf8Bytes instead of Encoding.UTF8.GetBytes |
| [STX2005](STX2005.md) | `System.Text.Xml.Performance` | `Info` | Yes | Parse or deserialize UTF-8 bytes directly instead of decoding to string first |
| [STX2006](STX2006.md) | `System.Text.Xml.Performance` | `Info` | Yes | Use allocation-free UTF-8 equality helpers instead of string properties |
| [STX2007](STX2007.md) | `System.Text.Xml.Performance` | `Info` | Yes | Avoid repeated UTF-16 string tag encoding in Utf8XmlWriter loops |
| [STX2008](STX2008.md) | `System.Text.Xml.Performance` | `Info` | — | Reuse Utf8XmlWriter or Utf8XmlStreamWriter across loop iterations via Reset |
| [STX2009](STX2009.md) | `System.Text.Xml.Performance` | `Info` | — | Consider pooled read-only Dom.XmlDocument.Parse when tree is never mutated |
| [STX2010](STX2010.md) | `System.Text.Xml.Performance` | `Info` | Yes | Prefer HttpRequest.BodyReader or HttpResponse.BodyWriter pipes over Body streams |

### Source Generator Companion Rules (`System.Text.Xml.SourceGeneration`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX2050](STX2050.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Type passed to XmlSerializerContext is not registered via [XmlSerializable] |
| [STX2051](STX2051.md) | `System.Text.Xml.Performance` | `Warning` | Yes | XmlSourceGenerationMode.Metadata disables generated fast serialization handlers |
| [STX2052](STX2052.md) | `System.Text.Xml.Usage` | `Warning` | — | XmlSourceGenerationOptions applied without any [XmlSerializable] registrations |
| [STX2053](STX2053.md) | `System.Text.Xml.Usage` | `Warning` | Yes | PreserveObjectReferences requires UseDataContractAttributes = true |
| [STX2054](STX2054.md) | `System.Text.Xml.Usage` | `Warning` | — | XmlSerializerContext has no generated Default property; reference System.Text.Xml.SourceGeneration |
| [STX2055](STX2055.md) | `System.Text.Xml.Performance` | `Warning` | — | Defining System.Globalization.CultureInfo disables generated fast-write handlers |

### Core BCL `System.Xml` & `DataContractSerializer` Migration

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX3001](STX3001.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate System.Xml.Serialization.XmlSerializer to System.Text.Xml.XmlSerializer |
| [STX3002](STX3002.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate System.Xml.Serialization attribute to System.Text.Xml.Serialization |
| [STX3003](STX3003.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate XmlAttributeOverrides to IXmlTypeInfoResolver.WithAddedModifier or XmlRootOverride |
| [STX3004](STX3004.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate DataContractSerializer to System.Text.Xml with DataContractXmlTypeInfoResolver |
| [STX3005](STX3005.md) | `System.Text.Xml.Migration` | `Info` | — | Register IXmlSerializable types with XmlSerializableConverterFactory for System.Text.Xml |
| [STX3006](STX3006.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate System.Xml.Serialization.XmlSerializerNamespaces to System.Text.Xml.Serialization |
| [STX3010](STX3010.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate System.Xml.Linq types to System.Text.Xml.Nodes or Dom.XmlDocument |
| [STX3011](STX3011.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate System.Xml.XmlDocument to Dom.XmlDocument or Nodes.XmlDocumentNode |
| [STX3012](STX3012.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate System.Xml.XmlReader to Utf8XmlReader or CoreXmlReader |
| [STX3013](STX3013.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate System.Xml.XmlWriter to Utf8XmlWriter or Utf8XmlStreamWriter |
| [STX3014](STX3014.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate XmlSerializerAssembly or sgen to System.Text.Xml.SourceGeneration |

### HTTP Streaming XML (`System.Net.Http.Xml`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX4001](STX4001.md) | `System.Text.Xml.Performance` | `Info` | Yes | Use PostAsXmlAsync/PutAsXmlAsync/PatchAsXmlAsync or XmlContent.Create instead of StringContent |
| [STX4002](STX4002.md) | `System.Text.Xml.Performance` | `Info` | Yes | Use streaming ReadFromXmlAsync or GetFromXmlAsync instead of buffering string or byte[] |
| [STX4003](STX4003.md) | `System.Text.Xml.Performance` | `Info` | — | Consider GetFromXmlAsAsyncEnumerable for streaming XML collection enumeration |
| [STX4004](STX4004.md) | `System.Text.Xml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload on HTTP XML extension methods and XmlContent.Create |
| [STX4005](STX4005.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Type passed to HTTP XML helper is not registered on XmlSerializerContext |
| [STX4006](STX4006.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Dispose HttpResponseMessage or standalone XmlContent |
| [STX4007](STX4007.md) | `System.Text.Xml.Usage` | `Info` | Yes | Forward CancellationToken to HTTP XML helper method |
| [STX4008](STX4008.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate manual HttpClient + System.Xml.Serialization.XmlSerializer to System.Net.Http.Xml |

### ASP.NET Core MVC Formatters (`System.Text.Xml.AspNetCore`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX4020](STX4020.md) | `System.Text.Xml.AOT` | `Warning` | Yes | Pass XmlSerializerContext directly instead of wrapping in SystemTextXmlOptions |
| [STX4021](STX4021.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Do not register both BCL XML formatters and System.Text.Xml formatters |
| [STX4022](STX4022.md) | `System.Text.Xml.Usage` | `Warning` | — | Do not mutate XmlSerializerOptions after passing to System.Text.Xml.AspNetCore |
| [STX4023](STX4023.md) | `System.Text.Xml.Usage` | `Warning` | — | Incompatible XmlSerializerOptions passed to System.Text.Xml.AspNetCore formatter |
| [STX4024](STX4024.md) | `System.Text.Xml.Performance` | `Info` | — | Avoid enabling AllowSynchronousIO when using System.Text.Xml.AspNetCore |
| [STX4025](STX4025.md) | `System.Text.Xml.Usage` | `Warning` | — | Invalid or reserved XML key written to ProblemDetails.Extensions |
| [STX4026](STX4026.md) | `System.Text.Xml.AOT` | `Info` (`Warning` under AOT) | Yes | Use XmlSerializerContext and register [FromBody] models in System.Text.Xml.AspNetCore |
| [STX4027](STX4027.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate Microsoft.AspNetCore.Mvc.Formatters.Xml to System.Text.Xml.AspNetCore |

### XML↔JSON & FHIR R4 Transcoding (`System.Text.Xml.Json` & `.AspNetCore`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX4040](STX4040.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache and reuse XmlJsonTranscoder and FhirDirectoryBridge instances |
| [STX4041](STX4041.md) | `System.Text.Xml.Usage` | `Warning` | — | Invalid XmlJsonTranscodeOptions configuration |
| [STX4042](STX4042.md) | `System.Text.Xml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlJsonTranscoder.FromContext over FromOptions when XmlSerializerContext is available |
| [STX4043](STX4043.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Unsupported or incomplete model configuration for XmlJsonTranscoder |
| [STX4044](STX4044.md) | `System.Text.Xml.Performance` | `Info` | — | Consider streaming XmlJsonTranscoder instead of deserializing and re-serializing POCO |
| [STX4045](STX4045.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate Newtonsoft.Json XML/JSON conversion to streaming System.Text.Xml.Json |

### Zstandard Streaming Compression (`System.Text.Xml.Compression`, `net11.0`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX4060](STX4060.md) | `System.Text.Xml.Security` | `Warning` | Yes | Specify a finite maxDecompressedBytes limit on ZstandardPipeReader |
| [STX4061](STX4061.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Dispose ZstandardPipeReader, ZstandardPipeWriter, or ZstdXmlDirectory resource properly |
| [STX4062](STX4062.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Complete ZstandardPipeWriter before disposing after direct XmlSerializer.SerializeAsync |
| [STX4063](STX4063.md) | `System.Text.Xml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload on ZstandardPipeWriter.SerializeAsync |
| [STX4064](STX4064.md) | `System.Text.Xml.Usage` | `Warning` | — | Check the boolean return value of ZstdXmlDirectoryStore.TryWriteHttpAsync |
| [STX4065](STX4065.md) | `System.Text.Xml.Security` | `Warning` | — | Review ZstdXmlDictionary HTTP negotiation and RFC 9842 authorization requirements |
| [STX4066](STX4066.md) | `System.Text.Xml.Performance` | `Warning` | — | Build ZstdXmlDirectoryBuilder off the ASP.NET Core request path |

### CoreWCF SOAP 1.1/1.2 & MTOM (`System.Text.Xml.CoreWCF`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX5001](STX5001.md) | `System.Text.Xml.Usage` | `Warning` | — | UseSystemTextXml is not supported with RPC, SOAP-encoded, or MessageVersion.None contracts |
| [STX5002](STX5002.md) | `System.Text.Xml.Usage` | `Warning` | — | Invalid SerializerContextType passed to UseSystemTextXml |
| [STX5003](STX5003.md) | `System.Text.Xml.Usage` | `Warning` | — | Unsupported operation signature or MessageContract shape for UseSystemTextXml |
| [STX5004](STX5004.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Invalid PreserveObjectReferences or missing OperationContract with UseSystemTextXml |
| [STX5005](STX5005.md) | `System.Text.Xml.Usage` | `Warning` | — | Potential WSDL-to-wire attribute drift on XmlSerializerFormat DTO |
| [STX5006](STX5006.md) | `System.Text.Xml.Performance` | `Info` | Yes | Pass XmlSerializerContext type or enable FormatFaults on UseSystemTextXml |
| [STX5007](STX5007.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate stock CoreWCF XML, MTOM, fault, or WS-Addressing usage to System.Text.Xml.CoreWCF |

### CoreWCF SOAP Security, WS-Security & IHE XUA (`System.Text.Xml.CoreWCF.Security`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX5010](STX5010.md) | `System.Text.Xml.Security` | `Warning` | Yes | Register System.Text.Xml.CoreWCF.Security middleware before UseServiceModel |
| [STX5011](STX5011.md) | `System.Text.Xml.Security` | `Warning` | Yes | Dispose ValidatedSoapEnvelope, ValidatedSoapAttachmentPackage, or VerifiedSoapAttachment |
| [STX5012](STX5012.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Invalid or incomplete System.Text.Xml.CoreWCF.Security configuration |
| [STX5013](STX5013.md) | `System.Text.Xml.Security` | `Warning` | — | Configure a shared ReplayCache for SOAP security validation options |
| [STX5014](STX5014.md) | `System.Text.Xml.Security` | `Warning` | — | Review SOAP security trust policy and body-protection scope |
| [STX5015](STX5015.md) | `System.Text.Xml.Security` | `Info` | — | Use WsTrustSerializer.ExtractIssuedSaml2AssertionUtf8 instead of reparsing with DOM |
| [STX5016](STX5016.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate stock CoreWCF message security or manual SAML validation to System.Text.Xml.CoreWCF.Security |

### XML Cryptography & `SignedXml` Migration (`System.Text.Xml.Cryptography`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX6001](STX6001.md) | `System.Text.Xml.Security` | `Warning` | Yes | Dispose System.Text.Xml.Cryptography verified/decrypted result or admission resource |
| [STX6002](STX6002.md) | `System.Text.Xml.Security` | `Warning` | — | Consume VerifiedXmlSelection or DecryptedXmlResult instead of original untrusted XML bytes |
| [STX6003](STX6003.md) | `System.Text.Xml.Security` | `Warning` | — | Review weakened XML cryptography trust policy, key fallback, or broad WholeDocument selector |
| [STX6004](STX6004.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Invalid System.Text.Xml.Cryptography profile, selector, ID rule, limits, or key ownership |
| [STX6005](STX6005.md) | `System.Text.Xml.AOT` | `Info` (`Warning` under AOT) | Yes | Prefer XmlSerializerContext overload on System.Text.Xml.Cryptography serialization APIs |
| [STX6006](STX6006.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Use streaming ComputeDigest instead of CanonicalizeToUtf8Bytes or ApplyToUtf8Bytes plus HashData |
| [STX6007](STX6007.md) | `System.Text.Xml.Performance` | `Info` | Yes | Prefer async streaming, fused serialize+sign/encrypt, or precompiled XPath filters |
| [STX6008](STX6008.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate XmlDsigExcC14NTransform or legacy algorithm URIs to System.Text.Xml.Cryptography |
| [STX6009](STX6009.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate SignedXml, EncryptedXml, or XmlDsigXPathTransform to System.Text.Xml.Cryptography |

### XPath 1.0, XSD 1.0 & ISO Schematron (`XPath`, `Schema`, `Schematron`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX7001](STX7001.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Invalid XmlNamespaceContext mutation, reserved prefix, or XPath budget/options |
| [STX7002](STX7002.md) | `System.Text.Xml.Usage` | `Warning` | — | Invalid XPath 1.0 syntax, undeclared namespace prefix, or scalar AsNodeSet misuse |
| [STX7003](STX7003.md) | `System.Text.Xml.Usage` | `Warning` | — | Do not escape XmlXPathDocument or XmlXPathNode past using Dom.XmlDocument scope |
| [STX7004](STX7004.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache compiled XmlXPathExpression or reuse XmlXPathDocument across queries |
| [STX7005](STX7005.md) | `System.Text.Xml.Performance` | `Info` | Yes | Use typed EvaluateString/Boolean/Number/NodeSet or SelectSingleNode instead of intermediate wrappers |
| [STX7006](STX7006.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate System.Xml.XPath to System.Text.Xml.XPath |
| [STX7007](STX7007.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Check XmlSchemaValidationResult.IsValid and use valid schema set/options |
| [STX7008](STX7008.md) | `System.Text.Xml.Security` | `Warning` | — | Review disabled XSD validation checks or unvalidated IXmlSchemaResolver I/O |
| [STX7009](STX7009.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache compiled XmlCompiledSchema and avoid per-call default XmlSchemaValidationOptions |
| [STX7010](STX7010.md) | `System.Text.Xml.Performance` | `Info` | Yes | Pass UTF-8 bytes directly or use ValidateAsync inside async methods |
| [STX7011](STX7011.md) | `System.Text.Xml.Migration` | `Info` | Yes | Migrate System.Xml.Schema validation to System.Text.Xml.Schema.XmlCompiledSchema |
| [STX7013](STX7013.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Check SchematronReport.IsValid, inspect Truncated, and use valid Schematron options |
| [STX7014](STX7014.md) | `System.Text.Xml.Security` | `Warning` | Yes | Review unvalidated ISchematronIncludeResolver I/O or forward CancellationToken |
| [STX7015](STX7015.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache compiled SchematronSchema and reuse Dom.XmlDocument across validations |
| [STX7016](STX7016.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate XslCompiledTransform-based Schematron to native System.Text.Xml.Schematron |

### XPath 2.0, RELAX NG & NVDL (`System.Text.Xml.XPath2`, `System.Text.Xml.RelaxNg`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX7020](STX7020.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache compiled XmlXPath2Expression instead of recompiling or calling extension helpers inside loops |
| [STX7021](STX7021.md) | `System.Text.Xml.Performance` | `Info` | Yes | Prefer typed EvaluateBoolean/Decimal/Double/String/Nodes over Evaluate(...).EffectiveBooleanValue() or AsNodes() |
| [STX7022](STX7022.md) | `System.Text.Xml.Security` | `Warning` | — | Review unsafe RegexMatchTimeout or unjailed XPath 2.0 / RELAX NG resolver I/O |
| [STX7023](STX7023.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Check RelaxNgValidationResult.IsValid or NvdlValidationResult.IsValid and inspect Truncated |
| [STX7024](STX7024.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache compiled RelaxNgSchema/NvdlSchema and prefer UTF-8 spans or ValidateAsync in async methods |

### ZIP & ECMA-376 OPC Packaging (`System.Text.Xml.Packaging.Zip`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX8001](STX8001.md) | `System.Text.Xml.Security` | `Warning` | — | Review dangerous ZIP/OPC security opt-ins and unbounded zip-bomb limits |
| [STX8002](STX8002.md) | `System.Text.Xml.Usage` | `Warning` | — | Invalid stored-first entry ordering or overlapping part stream/writer on ZIP/OPC writer |
| [STX8003](STX8003.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Call Finish() on ZIP/OPC writer or use await using and CompleteAsync() for async XmlZipXmlPartWriter |
| [STX8004](STX8004.md) | `System.Text.Xml.Performance` | `Info` | Yes | Prefer streaming OpenPartXmlReader/OpenPartXmlWriter over full-part buffering or UTF-16 decoding |
| [STX8005](STX8005.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate System.IO.Packaging.Package or ZipArchive with XML APIs to System.Text.Xml.Packaging.Zip |

### SVG Sanitizer, Trivia & Localization (`Svg.Sanitizer`, `Trivia`, `Localization`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX8010](STX8010.md) | `System.Text.Xml.Security` | `Warning` | — | Weakened SvgSanitizerOptions policy or high-risk SVG allowlist entry |
| [STX8011](STX8011.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache SvgSanitizer instance and avoid UTF-8 string decode before Sanitize |
| [STX8020](STX8020.md) | `System.Text.Xml.Security` | `Warning` | Yes | Avoid raw XML injection or disabled escaping in patcher and localization APIs |
| [STX8021](STX8021.md) | `System.Text.Xml.Usage` | `Warning` | — | Emit output from XmlSpanPatcher instead of original XmlTriviaDocument or discarding edits |
| [STX8022](STX8022.md) | `System.Text.Xml.Performance` | `Info` | Yes | Pass UTF-8 bytes directly to XmlTriviaDocument.Parse and use UTF-8 GetAttribute in loops |

### Catalogs, Linking & DTD Infoset (`Catalogs`, `Linking`, `DtdInfoset`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX8030](STX8030.md) | `System.Text.Xml.Security` | `Warning` | — | Review unsafe SSRF, DTD, or path-disclosure opt-in in Catalogs, Linking, or DtdInfoset |
| [STX8031](STX8031.md) | `System.Text.Xml.Security` | `Warning` | — | Fail-closed XML catalog resolution bypass |
| [STX8032](STX8032.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache XmlCatalog, parse XLinkGraph from UTF-8 bytes, and avoid UTF-8 string decoding |

### Trust, Verification Ordering & Regulated Messaging (`XAdES`, `ASiC`, `SAML 2.0`, `AS4`, `ISO 20022`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX8100](STX8100.md) | `System.Text.Xml.Security` | `Warning` | — | Do not call XadesTimestampCodec.CreateSyntheticTimestampToken outside test projects |
| [STX8101](STX8101.md) | `System.Text.Xml.Security` | `Warning` | — | Incomplete XAdES/ASiC configuration, verification order, or ignored IsValid |
| [STX8102](STX8102.md) | `System.Text.Xml.Security` | `Warning` | — | Weakened SAML 2.0 verification or unverified metadata parsing |
| [STX8103](STX8103.md) | `System.Text.Xml.Security` | `Warning` | — | Weakened AS4 / ebMS 3.0 replay cache, P-Mode, or GZip decompression limits |
| [STX8104](STX8104.md) | `System.Text.Xml.Security` | `Warning` | — | Ignored ISO 20022 LAU/validation result or disabled envelope compliance check |
| [STX8105](STX8105.md) | `System.Text.Xml.Migration` | `Info` | — | Migrate manual SignedXml or Microsoft.IdentityModel.Tokens.Saml2 code to System.Text.Xml.Saml2 or XAdES |

### Industry Vertical Companion Packages (`Wsdl`, `ReliableMessaging`, `Xbrl`, `Fpml`, `EInvoicing`, `TaxFiling`, `LegalDocML`, `Niem`, `CodeLists`, `Epub`, `Publishing`, `S1000D`, `Manufacturing`, `Geospatial.*`, `Media.*`, `BuildTools`, `Localization`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX8200](STX8200.md) | `System.Text.Xml.Usage` | `Warning` | Yes | Check vertical validation, delivery, and path-containment results |
| [STX8201](STX8201.md) | `System.Text.Xml.Security` | `Warning` | — | Review weakened vertical security, DTD, network, privacy, or compliance opt-ins |
| [STX8202](STX8202.md) | `System.Text.Xml.Security` | `Warning` | — | Validate build-file paths with BuildPathContainmentPolicy |
| [STX8203](STX8203.md) | `System.Text.Xml.Performance` | `Warning` | Yes | Cache compiled vertical assets and prefer UTF-8 fast paths |

### Cryptographic Lifecycle & Deprecation Governance (`System.Text.Xml.Cryptography`)

| Rule ID | Category | Default Severity | Code Fix | Summary |
| --- | --- | --- | :---: | --- |
| [STX9001](STX9001.md) | `System.Text.Xml.Security` | `Warning` | Yes | Deprecated Stage-2 XML security profile preset; migrate to strict classical replacement |
| [STX9002](STX9002.md) | `System.Text.Xml.Security` | `Warning` | Yes | Classical RSA or elliptic-curve key below strict classical floor (RSA-3072 / P-384) |
| [STX9003](STX9003.md) | `System.Text.Xml.Security` | `Warning` | Yes | Deprecated or weak classical XML cryptographic algorithm enum usage |
| [STX9004](STX9004.md) | `System.Text.Xml.Security` | `Info` | — | Dependency on System.Text.Xml.Cryptography.Legacy or LegacyCompat security tier API |
| [STX9005](STX9005.md) | `System.Text.Xml.Security` | `Info` | Yes | Prefer RSA-PSS or ECDSA P-384+ over RSASSA-PKCS1-v1_5 signature algorithms |
| [STX9006](STX9006.md) | `System.Text.Xml.Security` | `Warning` | — | Unauthenticated legacy AES-CBC encryption used without outer-signature guard |
| [STX9007](STX9007.md) | `System.Text.Xml.Security` | `Warning` | Yes | Deprecated legacy cryptography API scheduled for removal from Legacy |
| [STX9008](STX9008.md) | `System.Text.Xml.Security` | `Disabled` | — | Post-quantum or transition preset available for active classical preset |
| [STX9009](STX9009.md) | `System.Text.Xml.Security` | `Warning` | — | Evicted legacy algorithm URI passed outside System.Text.Xml.Cryptography.Legacy |

### Source Generator Diagnostics (`STXG001`–`STXG011`)

Emitted by `System.Text.Xml.SourceGeneration`, with IDE code fixes provided by `System.Text.Xml.CodeFixes`:

| Rule ID | Summary | Code Fix |
| --- | --- | --- |
| `STXG001` | Invalid `[XmlSerializable]` context declaration | Yes (adds `partial` modifier / fixes context shape) |
| `STXG002` | Unsupported model for source generation | No (guidance in generator diagnostic) |
| `STXG003` | Invalid generated metadata member | Yes (fixes member declaration) |
| `STXG004` | Invalid `XmlSourceGenerationMode` | Yes (rewrites to valid mode) |
| `STXG005` | Invalid generated runtime setting | Yes (fixes incompatible option) |
| `STXG006` | Ambiguous XML union contract | No (requires disambiguating union cases) |
| `STXG007` | Invalid closed-hierarchy polymorphism | No (requires fixing derived hierarchy) |
| `STXG008` | Redundant closed-hierarchy inference | Yes (removes redundant attribute/flag) |
| `STXG009` | Invalid open generic derived type | No (requires closing/constraining generic type) |
| `STXG010` | Invalid `[XmlEnum]` wire name | No (requires valid XML enum value) |
| `STXG011` | Ambiguous or invalid `[XmlChoiceIdentifier]` contract | No (requires aligning choice enum & elements) |
