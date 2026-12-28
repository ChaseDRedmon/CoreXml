# CoreXml.AspNetCore

> **Package Tier:** **Core Tier** (pre-1.0) — primary general-purpose package prioritized for API stability, performance, and cross-stack parity. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

ASP.NET Core MVC input and output formatters backed by `CoreXml`, targeting `net10.0` and `net11.0` (`IsAotCompatible=true`; depends on `CoreXml` and `Microsoft.AspNetCore.App`), using Kestrel's `PipeReader` (`Request.BodyReader`) and `PipeWriter` (`Response.BodyWriter`) with `AllowSynchronousIO = false`.

## Usage

### Reflection (default)

```csharp
using CoreXml.AspNetCore;

builder.Services
    .AddControllers()
    .AddCoreXmlFormatters();
```

### Source-generated `XmlSerializerContext`

```csharp
using CoreXml.AspNetCore;

builder.Services
    .AddControllers()
    .AddCoreXmlFormatters(MyXmlContext.Default);
```

## Features

- Non-blocking `PipeReader` / `PipeWriter` streaming (zero synchronous I/O required).
- Full object graph, collection, dictionary, attribute, namespace, nullable, and source-generated contract support.
- Strict XML 1.0 Fourth and Fifth Edition validation plus opt-in XML 1.1 / Namespaces 1.1 (`XmlSerializerOptions.XmlVersion = XmlVersion.Xml11`, which cannot be combined with `Xml10Edition.Fourth`), with RFC-compliant `application/xml` and `text/xml` content negotiation.
- Supports `application/*+xml` and `text/*+xml`. Use `[Produces]` for a specific vendor response type.
- Accepts UTF-8 and UTF-16. Select single-byte legacy **request** encodings in MVC with `XmlSerializerOptions.AllowLatin1AndWindows1252`. This enables ISO-8859-1 and Windows-1252 (including `cp1252`) without changing process-wide code page registration. For broader in-band XML encoding declarations beyond UTF-8/UTF-16 (such as UTF-32 or regional/custom codecs like Shift_JIS or ISO-8859-2) on `CoreXml` readers/deserializers, see `XmlSerializerOptions.AllowAdditionalEncodings` and `XmlSerializerOptions.EncodingProvider`. The default output choices stay Unicode.

## Transport and errors

The [RFC 7303 encoding rules](https://www.rfc-editor.org/rfc/rfc7303.html#section-3.2) give the BOM priority over a generic UTF-16 label and single-byte charsets. A UTF-16 BOM that contradicts an explicit UTF-16 byte order fails model binding. The decoder preserves declarations and reads incrementally. UTF-16BE requests can use `charset=utf-16` with a BOM or `charset=utf-16be` without one. Generic `charset=utf-16` responses carry one BOM. Explicit `utf-16le` and `utf-16be` responses omit it. Non-UTF-8 transcoding streams asynchronously via `XmlEncoding` using bounded 16 KiB pooled blocks (with reduced allocations across charset parsing, `ProblemXml`, and `CoreXmlInputFormatter`). Output errors may leave an incomplete prefix. The formatter never closes the HTTP body.

For `Accept: application/problem+xml` the formatter handles the exact framework types `ProblemDetails`, `ValidationProblemDetails` and `HttpValidationProblemDetails`, including MVC automatic model validation. It writes [RFC 9457 Appendix B](https://www.rfc-editor.org/rfc/rfc9457.html#appendix-B) elements in `urn:ietf:rfc:7807`, independently of model metadata. This is an output contract. Existing JSON negotiation and `SerializableError` handling stay with MVC.

- The five standard members are emitted when present. Validation messages use `errors/i/field` and `errors/i/detail`. A key such as `patient[0].id` is character data.
- Extension names must be XML local names and cannot replace standard members or validation errors. Values may be strings, booleans, integral types up to 64 bits, finite floating-point numbers, decimals, GUIDs, JSON elements, lists and string/object key-value sequences. Array items use `i`. Nulls and empty containers produce empty elements. Arbitrary CLR objects have no implicit schema and are rejected. The representation cannot distinguish an empty array from an empty object or a single-member object named `i` from an array.
- Problem output uses the XML writer's 16 MiB document limit and the smaller of the configured depth and 64. The checks also bound cycles in extension data.

The MVC integration tests run TestServer and loopback Kestrel with synchronous I/O disabled. The trimmed and NativeAOT smoke program (`AotGate`) exercises the generated formatter directly across `net10.0` and `net11.0`. This does not establish deployment support for the whole MVC application.

## Documentation

- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Security Policy](https://github.com/ChaseDRedmon/CoreXml/blob/main/SECURITY.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
