# CoreXml.Http

> **Package Tier:** **Core Tier** (pre-1.0) — primary general-purpose package prioritized for API stability, performance, and cross-stack parity. See [Package Tiers](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/PACKAGES.md#package-tiers).

`HttpClient` and `HttpContent` XML serialization extensions (`GetFromXmlAsync`, `PostAsXmlAsync`, `PutAsXmlAsync`, `PatchAsXmlAsync`, `DeleteFromXmlAsync`, `GetFromXmlAsAsyncEnumerable`, `ReadFromXmlAsync`, `ReadFromXmlAsAsyncEnumerable`) and `XmlContent` backed by `CoreXml` — mirroring `System.Net.Http.Json` with async UTF-8 streaming, source-generated `XmlSerializerContext` support, and `IsAotCompatible=true` on `net10.0` and `net11.0`. Depends only on `CoreXml`.

## Usage

```csharp
using CoreXml.Http;
using CoreXml.Serialization;

// GET & deserialize (reflection or source-generated context)
Order? order = await httpClient.GetFromXmlAsync<Order>("/api/orders/42", OrderContext.Default, ct);

// POST / PUT / PATCH with streaming XmlContent
using HttpResponseMessage response = await httpClient.PostAsXmlAsync("/api/orders", order, OrderContext.Default, ct);
response.EnsureSuccessStatusCode();
Order? created = await response.Content.ReadFromXmlAsync<Order>(OrderContext.Default, ct);

// DELETE & deserialize response XML
Order? deleted = await httpClient.DeleteFromXmlAsync<Order>("/api/orders/42", OrderContext.Default, ct);

// Stream an IAsyncEnumerable<T> of scalar or complex XML items via XmlSerializer.DeserializeAsyncEnumerable<T>
await foreach (Order? item in httpClient.GetFromXmlAsAsyncEnumerable<Order>("/api/orders", options, ct))
{
    // ...
}
```

## Encoded input and output

[XML MIME handling](https://www.rfc-editor.org/rfc/rfc7303#section-3.2)
uses an initial UTF-8, UTF-16LE or UTF-16BE BOM to choose the decoder,
including when a single-byte charset was specified. With no BOM, a
recognized explicit non-UTF-8 charset selects the decoder. Generic
`utf-16` defaults to little endian without a mark for compatibility.
Explicit `utf-16le` and `utf-16be` still reject an opposite-endian mark.
The declaration remains in the decoded XML for syntax and quota checks.
A conflicting declaration does not re-decode transport-selected text.

Without a charset, XML byte detection uses the configured profile. Explicit
`utf-8` or `utf8` without a BOM requires UTF-8. A conflicting declaration
or an unmarked UTF-16 signature fails even if legacy codecs are enabled.
`utf8` is a MIME alias only.
`us-ascii` and `ascii` select a strict transport decoder. `windows-1252`
and `cp1252` work without global provider registration or an additional
runtime package. They are distinct from `iso-8859-1` and `latin1`.
For output, unrepresentable characters in text, attributes or names
raise `EncoderFallbackException`. This library does not replace such
characters with question marks or synthesize numeric character references.

The read adapter borrows the response stream and uses fixed-size pooled
blocks. Object results are returned after the XML has been consumed.
The same async restrictions on DTDs, quotas and custom converters apply
to transcoded inputs. The parser can buffer individual tokens, user
models and union replay separately. Async enumeration (`ReadFromXmlAsAsyncEnumerable<T>` / `GetFromXmlAsAsyncEnumerable<T>`) delegates to `XmlSerializer.DeserializeAsyncEnumerable<T>` (supporting both scalar and complex items) and may yield before
EOF. A malformed suffix can fail a later iteration. Read-ahead may also
detect an error in the current block before returning any item. The
first observed failure wins. The reader does not drain after an error
or early disposal. Finish enumeration before treating the full message
as valid. Decoder byte indexes exclude a removed preamble.

## Outgoing character encodings

`XmlContent` defaults to UTF-8 without a byte order mark (BOM). For a document beginning with `<`, both `CopyTo` and `CopyToAsync` produce these UTF-16 prefixes.

| HTTP charset | First bytes (hex) | Byte order |
| --- | --- | --- |
| `utf-16` | `FF FE 3C 00` | Little-endian with one BOM |
| `utf-16le` | `3C 00` | Little-endian without a BOM |
| `utf-16be` | `00 3C` | Big-endian without a BOM |

[RFC 7303 §3.3](https://www.rfc-editor.org/rfc/rfc7303.html#section-3.3) requires the BOM for generic UTF-16 and forbids it for the two explicit byte orders. It also recommends an in-band encoding declaration for those explicit labels. The default serializer omits the XML declaration and `XmlContent` does not insert one.

Previously, `XmlContent` emitted a BOM for both explicit labels. Those bodies are now two bytes shorter, so recompute byte counts and hashes or signatures based on the wire bytes. If your receiver requires a BOM and accepts little-endian XML, use `utf-16`. Reads still accept older explicit-endian bodies with a matching BOM.

For non-UTF-8 writes, reflection and generated models now stream UTF-8 through a strict incremental encoder. The adapter uses pooled blocks and submits at most 16 KiB per destination write. ASCII bytes can pass straight through to ASCII, Latin-1 or Windows-1252 when the UTF-8 decoder has no pending sequence. The sink leaves the destination open. The serializer can still retain individual values, attributes, pending tags and converter output.

A later model, encoding, cancellation or I/O failure can leave a prefix on the wire, including a generic UTF-16 BOM. Discard that message. Callers needing atomic delivery must stage and commit their own output. Handwritten contexts without directly declared generated registrations (including subclasses that inherit a string serializer or supply an override) that provide a complete document via `TrySerializeToString` retain the existing string preflight and chunked encoding behavior. This explicit custom hook can allocate a document-sized string.

`XmlContent` preserves the caller's `SynchronizationContext` during asynchronous serialization and emits UTF-16 preambles without extra per-call allocations.

## MTOM/XOP and Streaming Multipart

`CoreXml.Http` adds transport helpers on top of `CoreXml.Mtom` without pulling `System.Net.Http` into core `CoreXml`:

- **Typed POCO MTOM (`MtomXmlContent`, `PostAsMtomXmlAsync`, `PutAsMtomXmlAsync`, `GetFromMtomXmlAsync`, `ReadFromMtomXmlAsync`)**: precomputes the matching `multipart/related; type="application/xop+xml"` `Content-Type` header before streaming starts, supports both reflection and AOT-safe `XmlSerializerContext` overloads, and enforces `XmlXopLimits` with `FileOptions.DeleteOnClose` temp-file spill.
- **Raw SOAP 1.2 / ITI-39 MTOM (`MtomPackageContent`, `GetMtomPackageAsync`, `ReadMtomPackageAsync`, `IsMtomContent`)**: streams custom envelopes and binary attachments directly through `XmlMtomPackageWriter` / `XmlMtomPackageReader`. `PostAsMtomXmlAsync` and `PutAsMtomXmlAsync` send with `HttpCompletionOption.ResponseHeadersRead` so large MTOM responses are never buffered into memory.
- **Zero-spill streaming multipart (`ReadAsMultipartReaderAsync`)**: wraps any `multipart/*` response (including IHE ITI-39 MTOM or DICOMweb WADO-RS `multipart/related; type="application/dicom"`) in a bounded, SIMD-accelerated `XmlMultipartReader`. Dispose the returned reader when finished (it closes the HTTP content stream) and keep the owning `HttpResponseMessage` alive while iterating sections.

```csharp
using CoreXml.Http;
using CoreXml.Mtom;

// Typed MTOM round-trip (AOT-safe XmlSerializerContext overload)
using HttpResponseMessage response = await client.PostAsMtomXmlAsync("/iti39", request, MyContext.Default, startInfo: "application/soap+xml", cancellationToken: ct);
response.EnsureSuccessStatusCode();
if (response.Content.IsMtomContent())
{
    using XmlMtomDeserializationResult<RetrieveResponse> result =
        await response.Content.ReadFromMtomXmlAsync<RetrieveResponse>(MyContext.Default, limits, ct);
}

// Raw SOAP 1.2 / ITI-39 MTOM package
using var packageContent = new MtomPackageContent(async (writer, token) =>
{
    await using Stream root = await writer.OpenRootXmlStreamAsync(token);
    await root.WriteAsync(soapEnvelopeUtf8, token);
    writer.RegisterAttachment(pdfStream, "application/pdf");
});

// Zero-spill streaming multipart (e.g., large ITI-39 attachments or WADO-RS application/dicom)
using HttpResponseMessage mpResponse = await client.GetAsync("/studies/1.2.3", HttpCompletionOption.ResponseHeadersRead, ct);
mpResponse.EnsureSuccessStatusCode();
await using XmlMultipartReader reader = await mpResponse.Content.ReadAsMultipartReaderAsync(multipartOptions, ct);
while (await reader.ReadNextSectionAsync(ct) is { } section)
{
    await using Stream partBody = section.Body;
    // Stream partBody directly to disk or downstream sink
}
```

## Documentation

- [Getting Started](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/GETTING-STARTED.md)
- [Feature Map & Guide](https://github.com/ChaseDRedmon/CoreXml/blob/main/docs/FEATURES.md)
- [Security Policy](https://github.com/ChaseDRedmon/CoreXml/blob/main/SECURITY.md)
- [Repository](https://github.com/ChaseDRedmon/CoreXml)
