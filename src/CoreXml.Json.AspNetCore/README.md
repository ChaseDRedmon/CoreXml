# CoreXml.Json.AspNetCore

> **Package Tier:** **Preview Platform / Protocol Companion** (pre-1.0) — opt-in companion built on Core Tier primitives; APIs may evolve more rapidly before 1.0. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

An opt-in `net10.0` / `net11.0` (`IsAotCompatible=true`) ASP.NET Core package depending on `CoreXml.Json` and `Microsoft.AspNetCore.App`. Use `FhirDirectoryBridge` on a **dedicated conversion endpoint**. It maps the UTF-8 [FHIR R4 directory subset](https://github.com/ChaseDRedmon/CoreXml/blob/main/src/CoreXml.Json/README.md#fhir-r4-directory) between `application/fhir+xml` and `application/fhir+json`. Input and output are the live request and response pipes. The bridge is stateless across requests.

```csharp
using CoreXml.Json;
using CoreXml.Json.AspNetCore;

var bridge = new FhirDirectoryBridge(new XmlJsonTranscodeOptions
{
    MaxDocumentBytes = 16 * 1024 * 1024,
    MaxBufferedBytes = 64 * 1024,
});
app.MapPost("/convert-directory", bridge.TranscodeAsync);
```

The destination is always the opposite format. An absent `Accept` permits it. Specific exclusions take precedence over wildcards, including a matching `charset=utf-8` or `fhirVersion=4.0` parameter. Equally specific matches use the lowest quality. The response varies by `Accept`. See [FHIR HTTP](https://hl7.org/fhir/R4/http.html) and [HTTP content negotiation](https://www.rfc-editor.org/rfc/rfc9110.html#section-12.5.1).

| HTTP status | Reason before reading the body |
|---|---|
| 400 | Invalid media range syntax or quality weight |
| 406 | Output media type excluded |
| 413 | Known input length exceeds the configured document size |
| 415 | Unsupported media type, parameter, charset, FHIR version or content coding |

For large conversions use a client that consumes the response during upload, or provision sufficient HTTP flow-control credit for the bounded exchange. Apply a transport timeout to both directions. The caller handles authorization, decompression, transport timeouts, rate limits, resource validation, failure responses and audit policy. Streaming allows response bytes to reach a peer before the entire input is accepted. Conversion errors and cancellation propagate to the caller. Abort an already started response on failure. Handle unstarted failures according to local policy. Avoid logging sensitive payloads. This helper does not implement a FHIR server or preserve digital signatures.

The benchmark host has a separate `--fhir-transcode --verify` command. It checks both directions on synthetic 50- and 500-entry directory Bundles over loopback HTTP/2. For three measured trials use `--fhir-transcode --csv <new-path> --commit <40-hex>` on the Release build.

## Documentation

- [CoreXml.Json](https://github.com/ChaseDRedmon/CoreXml/blob/main/src/CoreXml.Json/README.md)
- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
