# System.Text.Xml.AspNetCore

ASP.NET Core input/output formatters that bind XML request bodies and responses to
and from models using `System.Text.Xml`'s asynchronous serializer.

## Usage

```csharp
using System.Text.Xml.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddMvc().AddSystemTextXmlFormatters();
var app = builder.Build();
app.UseRouting();
app.MapControllers();
```

You can also pass a source-generated `XmlSerializerContext` or custom `XmlSerializerOptions`:

```csharp
builder.Services.AddMvc().AddSystemTextXmlFormatters(MyXmlContext.Default);
```

The formatters handle the `application/xml`, `text/xml`, and `application/*+xml`
media types for request bodies and responses. Input is read as UTF-8 (no BOM) or
UTF-16 LE; output is written as UTF-8 or UTF-16 using non-blocking asynchronous I/O
(`AllowSynchronousIO = false` compatible, including `Encoding.CreateTranscodingStream`
transcoding).

## Supported Scope and Limitations

- **Flat-scalar input only (`CanReadType`).** The read path relies on
  `XmlSerializer.DeserializeAsync<T>`, which supports only built-in scalar
  contracts (`string`, `int`, `bool`, enums, and the other built-in scalar types)
  without custom converters and with DTDs prohibited. Unsupported model types are
  declined by `CanReadType` during MVC content negotiation.
- **Flat-object output only (`CanWriteType`).** The write path relies on
  `XmlSerializer.SerializeAsync<T>`, which supports flat object contracts whose
  members are limited to `string`, `int`, `bool`, and nullable `int`/`bool` without
  custom converters. Unsupported types (scalars, collections, nested object graphs,
  types missing from a configured `XmlSerializerContext`, etc.) are declined by
  `CanWriteType` during MVC content negotiation.
- **Scalar root element name.** For a scalar, the root element must be the .NET type
  name (the same convention the serializer uses when writing), e.g.
  `<String>hello</String>` or `<Int32>7</Int32>` — not `<name>` or `<count>`.
- **Encoding.** Input must be UTF-8 (no BOM) or UTF-16 LE; output is UTF-8 or UTF-16.
  Other character sets are not supported.
- **Error & cancellation mapping.** `XmlProcessingException` and scalar parse errors
  on input map to `ModelState` validation errors (`400 Bad Request`). Request
  cancellation (`OperationCanceledException` when `HttpContext.RequestAborted` is
  signaled) propagates on both input and output paths.
- **Trimming / NativeAOT.** Because `System.Text.Xml`'s async APIs and runtime
  generic delegate binding are annotated with `[RequiresUnreferencedCode]` and
  `[RequiresDynamicCode]`, the formatter constructors and builder extensions carry
  the matching annotations.

## Interop caveat

This adapter's wire format follows `System.Text.Xml`'s serializer, not the
`System.Xml` XML schema. The root element for a scalar is the .NET type name. When
interoperating with clients that expect a different root element (for example a
document with a custom element name), use the synchronous `XmlSerializer` API, which
supports arbitrary root names and object graphs, rather than the async formatters.
