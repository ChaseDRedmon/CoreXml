# System.Text.Xml.AspNetCore

ASP.NET Core MVC input and output formatters backed by `System.Text.Xml`, using Kestrel's `PipeReader` (`Request.BodyReader`) and `PipeWriter` (`Response.BodyWriter`) with `AllowSynchronousIO = false`.

## Usage

### Reflection (default)

```csharp
using System.Text.Xml.AspNetCore;

builder.Services
    .AddControllers()
    .AddSystemTextXmlFormatters();
```

### Source-generated `XmlSerializerContext`

```csharp
using System.Text.Xml.AspNetCore;

builder.Services
    .AddControllers()
    .AddSystemTextXmlFormatters(MyXmlContext.Default);
```

## Features

- Non-blocking `PipeReader` / `PipeWriter` streaming (zero synchronous I/O required).
- Full object graph, collection, dictionary, attribute, namespace, nullable, and source-generated contract support.
- Strict XML 1.0 Fourth and Fifth Edition validation with RFC-compliant `application/xml` and `text/xml` content negotiation.
- Declines ASP.NET Core framework error types (`ProblemDetails`, `SerializableError`) cleanly so standard problem-details formatters handle them.
