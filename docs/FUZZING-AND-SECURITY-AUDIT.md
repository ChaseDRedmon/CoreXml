# System.Text.Xml Security, Conformance & Fuzzing Audit and Runbook

This document records the verified repository API & test-gap inventory (Milestone 1) and the operational runbook for multi-target fuzzing, crash triage, and CI regression gates.

## 1. Verified Package & API Inventory

| Package | TFMs | Key Entry Points | Default Quotas / Security Controls |
| --- | --- | --- | --- |
| `System.Text.Xml` | `net10.0;net11.0` | `Utf8XmlReader`, `Utf8XmlWriter`, `Utf8XmlStreamWriter`, `Utf8XmlStartTag`, `XmlSerializer`, `XmlSerializerOptions` (`CreateReader`, `CreateEventReader`, `ValidateInternalDtd`), `XmlMultipartReader`, `System.Text.Xml.Dom.XmlDocument` (`Parse`, `ParseAsync`) | `AllowDtd = false`, `ExternalDtdResolver = null`, `MaxDepth = 64` (1..1024), `MaxCharactersInDocument = 16 MiB`, `MaxCharactersFromEntities = 1 MiB`, `Utf8XmlReaderOptions` (`MaxDepth = 64`, `MaxNameLength = 4096` UTF-8 bytes, `MaxAttributes = 256`, `MaxNamespaceDeclarations = null`, `FragmentMode = false`, `DtdProhibited`), `XmlExternalDtdLimits` (32 resources, 1 MiB/res, 4 MiB total, depth 32/16), typed `Dom.XmlDocument` quota exceptions (`XmlProcessingException` / `XmlProcessingFailureKind`) |
| `System.Text.Xml.Cryptography` | `net10.0;net11.0` | `Utf8Canonicalizer` (Exc-C14N 1.0 w/ & w/o comments, Inclusive C14N 1.0 & 1.1), `XmlEnvelopedSignature`, `XmlStreamingSignature`, `XmlEncryption` (AES-256/128-GCM + RSA-OAEP-SHA256), `XmlSecurityPreflight`, `XmlSecurityAdmissionGate` | `XmlSecurityLimits` (`MaxInputBytes = 1 MiB`, `MaxDecodedCharacters = 1,048,576`, `MaxDepth = 64`, `MaxAttributesPerElement = 64`, `MaxNamespaceBindings = 64`, `MaxIdsInDocument = 256`, `MaxReferences = 8`, `MaxTransformsPerReference = 4`, `MaxCertificatesInKeyInfo = 4`, `MaxDecodedBase64Bytes = 256 KiB`, `MaxEncryptedNodes = 8`, `MaxExpandedCanonicalBytes = 2 MiB`, `MaxAggregateWorkUnits = 500_000`). Legacy SHA-1, MD5, AES-CBC, RSA-PKCS1-v1.5, DTDs, and external URIs permanently rejected. |
| `System.Text.Xml.CoreWCF` | `net10.0;net11.0` | `UseSystemTextXmlAttribute`, `StxMtomMessageEncodingBindingElement`, `StxSoapFaultSerializer`, `StxXmlObjectSerializer`, `WsAddressingHeaders` | Rejects `OperationFormatUse.Encoded`, `Style.Rpc`, `MessageVersion.None`, relative actors, SOAP 1.2 `role/none`, and `WriteDocType`/`WriteProcessingInstruction`/`WriteRaw` on bridge writer; enforces `MaxDepth`, `MaxCharactersInDocument`, and `XmlDictionaryReaderQuotas`. |
| `System.Text.Xml.CoreWCF.Security` | `net10.0;net11.0` | `XuaSamlAssertionValidator` / `XuaSoapSecurityMiddleware`, `WsSecuritySoapProtector` / `WsSecuritySoapMiddleware`, `SoapAttachmentProcessor` / `SoapAttachmentMiddleware`, `WsTrustSerializer`, `BoundedMemoryReplayCache` | SOAP 1.2 only (SOAP 1.1 rejected fail-closed), `RequireMustUnderstand = true`, `ClockSkew = 0` (0..15m), `MaxTimestampLifetime = 10m` (max 24h), `BoundedMemoryReplayCache` (65,536 entries), `SoapAttachmentLimits` (`MaxParts = 16`, `MaxDecodedBytesPerPart = 16 MiB`, `MaxAggregateDecodedBytes = 32 MiB`). |
| `System.Text.Xml.Compression` | `net11.0` | `ZstandardPipeReader`, `ZstandardPipeWriter`, `ZstdXmlDictionary`, `ZstdXmlDirectoryBuilder<TKey>`, `ZstdXmlDirectoryStore<TKey>` | `maxDecompressedBytes` cumulative cap checked per 16 KiB decode block, `ZstandardDecompressionOptions.MaxWindowLog2`, `DirectoryFrame.Limit = 4 MiB`, pooled idle decoders capped at 4. |
| `System.Text.Xml.Json` | `net10.0;net11.0` | `XmlJsonTranscoder` (convention, `FromContext`, `FromMetadata`, `FromOptions`, `ForFhirR4Directory`), `XmlJsonTranscodeOptions` | `MaxDepth = 64` (1..4096; FHIR max 128), `MaxAttributes = 256` (0..65535), `MaxTokenBytes = 1 MiB`, `MaxBufferedBytes = 1 MiB`, `MaxDocumentBytes = 64 MiB` (input & output independently). |
| `System.Text.Xml.Json.AspNetCore` | `net10.0;net11.0` | `FhirDirectoryBridge` (`TranscodeAsync`) | Up-front `Content-Length > MaxDocumentBytes` -> `413`, non-`identity` `Content-Encoding` / invalid `Content-Type` -> `415`, bad `Accept` -> `400`, unacceptable format -> `406`, streaming enforcement on unknown length & expanded output. |

## 2. Priority Gap Summary Addressed by This Milestone

1. **Fuzzing Infrastructure (`tools/System.Text.Xml.Fuzzing`):** Previously zero randomized or coverage-guided fuzz harnesses existed. Added a 7-target harness (`reader`, `pipe`, `c14n`, `xsw`, `zstd`, `soap`, `json`) using deterministic 4-byte control headers, seed corpora, SharpFuzz + `libfuzzer-dotnet` support, and a built-in bounded mutation/replay driver.
2. **SOAP 1.1/1.2 & CoreWCF Protocol Coverage:** Added live wire tests for `<!DOCTYPE>` and PI handling, `VersionMismatch`, `mustUnderstand` lexical/value equivalence and short-circuiting without operation execution, actor/role/`relay` semantics (`role/none`, `ultimateReceiver`, `next`), SOAP 1.1 vs 1.2 fault schemas, envelope ordering/cardinality, MTOM negative paths, and SOAP Encoding rejection.
3. **Cryptography, XSW, WS-Security & XUA SAML 2.0:** Added explicit Exc-C14N / C14N 1.0 / C14N 1.1 idempotency tests, SAML/XMLDSig XSW clone-and-wrap & cross-ID-attribute collision & namespace-shift & `PrefixList`-tampering tests, XML Encryption 1.1 invalid-UTF8/empty-content/multi-element/type edge cases, WS-Security `ClockSkew`/`MaxTimestampLifetime`/malformed timestamp tests, and XUA `Conditions`/`SubjectConfirmation`/HoK/SenderVouches/XUA-attribute tests.
4. **Zstandard, XML<->JSON & FHIR R4:** Added incremental decompression-bomb tests, exact byte-cap & window-log boundaries, multi-offset corrupt/truncated frames, live async 1-byte `Pipe` chunking, clean disposal/teardown guards, full `WireKind` scalar coercion, convention/schema/FHIR malformed inputs, deep/wide quota boundaries, and HTTP bridge `413`/`415`/`406`/`400`/output-expansion/cancellation/concurrency tests.
5. **Permanent Fuzz Regressions (`tests/System.Text.Xml.FuzzRegressions`):** Added an xUnit regression project replaying minimized artifacts (preserving the 4-byte control header) and synthetic security/bomb/malformed-frame invariants.

## 3. Fuzzing Runbook & CI Maintenance

### Harness Input Framing (4-Byte Control Header)

Every fuzz input is framed as:
- `input[0]`: `flags` (`bit0`: `AllowDtd`; `bit1`: `SingleByteChunking`; `bit2`: `UseXml11` / `JsonToXml` / `ZstdLowWindow`; `bit3`: `UseXml10Fourth`; `bit4`: `UsePrefixList`; `bit5`: `UseFramedSequence`)
- `input[1]`: `chunkHint` (`Math.Max(1, input[1])`, chunk size for `PipeReader` / `ReadOnlySequence<byte>` / Zstd streaming)
- `input[2]`: `mutationSelector` (selects XSW, SOAP/WS-Security/XUA, C14N algorithm, Zstd, or JSON mode)
- `input[3]`: `secondarySelector` (quota/profile selector)
- `input[4..]`: raw or structured payload bytes

### Running with SharpFuzz + `libfuzzer-dotnet` (Linux)

```bash
# 1. Build & publish the fuzzing harness (net11.0 includes zstd; net10.0 covers all other targets)
tools/System.Text.Xml.Fuzzing/run-fuzz.sh sharpfuzz reader 60

# 2. Available targets: reader | pipe | c14n | xsw | zstd | soap | json
tools/System.Text.Xml.Fuzzing/run-fuzz.sh sharpfuzz c14n 60
tools/System.Text.Xml.Fuzzing/run-fuzz.sh sharpfuzz xsw 60
tools/System.Text.Xml.Fuzzing/run-fuzz.sh sharpfuzz zstd 60
tools/System.Text.Xml.Fuzzing/run-fuzz.sh sharpfuzz soap 60
```

The script instruments only the shipping `System.Text.Xml*.dll` target assemblies (keeping BCL/runtime assemblies uninstrumented) and invokes `libfuzzer-dotnet` with bounded `-rss_limit_mb=2048 -timeout=10 -max_len=65536`.

### Running Built-In In-Process Mutation Fuzzing (Zero Native Dependencies)

```bash
# Smoke campaign across all targets (CI or local)
tools/System.Text.Xml.Fuzzing/run-fuzz.sh smoke

# Targeted bounded run (e.g. 15 seconds on reader)
tools/System.Text.Xml.Fuzzing/run-fuzz.sh inproc reader 15
```

### Crash Triage, Minimization & Corpus Hygiene

```bash
# 1. Deterministic replay of a crash artifact
tools/System.Text.Xml.Fuzzing/run-fuzz.sh replay reader ./artifacts/fuzz-crashes/crash-xxxx

# 2. Minimize with libfuzzer-dotnet (when using SharpFuzz)
FUZZ_TARGET=reader libfuzzer-dotnet -minimize_crash=1 -exact_artifact_path=./min-crash \
  -timeout=10 -rss_limit_mb=2048 --dotnetexec="$(which dotnet)" \
  --target_path=./artifacts/fuzz-bin/System.Text.Xml.Fuzzing.dll ./artifacts/fuzz-crashes/crash-xxxx

# 3. Promote verified minimized artifact to seed corpus & compact with -merge=1
cp ./min-crash tools/System.Text.Xml.Fuzzing/corpora/corpus_xml/
libfuzzer-dotnet -merge=1 ./corpus_merged tools/System.Text.Xml.Fuzzing/corpora/corpus_xml

# 4. Run permanent CI regression suite
dotnet test tests/System.Text.Xml.FuzzRegressions/System.Text.Xml.FuzzRegressions.csproj -c Release
```
